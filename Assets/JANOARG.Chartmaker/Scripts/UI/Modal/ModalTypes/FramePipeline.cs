using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;

namespace JANOARG.Chartmaker.UI.Modal.ModalTypes
{
    /// <summary>
    /// Render -> pack -> async readback -> pipe, where every frame owns the resources
    /// its readback touches.
    ///
    ///   free --TrySubmitNext--> inFlight --Poll (in order)--> toWrite --writer thread--> free
    ///
    /// Main thread: renders the scene into the shared target, packs it to I420 into the
    /// frame's own target with the pack shader, and issues a readback of that target.
    /// When the readback lands it copies the bytes out of the request into the frame's
    /// own buffer and hands the frame over.
    /// Writer thread: writes the buffer to the pipe, then recycles the frame.
    ///
    /// The shared camera target is reused immediately: the pack blit reads it in GPU
    /// command order and nothing ever reads it back. The only thing a readback samples
    /// is the frame's own packed target, which is not redrawn until the frame has been
    /// through the writer, so nothing is overwritten under a pending request.
    ///
    /// Readbacks use the plain callback-less Request overload. RequestIntoNativeArray
    /// only works in the editor: in a player it silently returns a default 0x0 request.
    /// </summary>
    public sealed class FramePipeline : IDisposable
    {
        sealed class Frame
        {
            public RenderTexture Packed;
            public NativeArray<byte> Bytes;
            public AsyncGPUReadbackRequest Req;
            public bool Ready;   // Bytes already hold the frame (sync path)
            public int Index;
            public int Retries;

            // Diagnostics, captured at submit time.
            public int SubmitFrame;      // Time.frameCount when the request was issued
            public float SubmitTime;     // Time.realtimeSinceStartup
            public string SubmitContext; // RT state and stack, only for the first few frames
        }

        readonly int _streamBytes, _texW, _texH, _total, _maxInFlight;
        readonly bool _bgra;
        readonly Stream _sink;
        readonly Action<int> _renderScene;
        readonly RenderTexture _shared;
        readonly Material _pack;

        readonly Frame[] _all;
        readonly ConcurrentQueue<Frame> _free = new();
        readonly Queue<Frame> _inFlight = new();   // main thread only
        readonly BlockingCollection<Frame> _toWrite = new();
        readonly Thread _writer;

        Texture2D _syncTex;
        int _submitted;
        int _written;
        int _consecutiveFallbacks;
        bool _disposed;
        volatile Exception _error;

        public bool UseAsync = SystemInfo.supportsAsyncGPUReadback;
        public int AsyncFailures;
        public int SyncFallbacks;

        // Failures by attempt: [0] = first request, [1] = first retry, [2] = second retry.
        public readonly int[] FailuresByAttempt = new int[3];

        const int VerboseFailureLogs = 8;   // individual failures logged in full
        const int ContextFrames = 8;        // frames whose submit-site stack is kept
        int _failureLogs;
        int _minFailAge = int.MaxValue, _maxFailAge, _minOkAge = int.MaxValue, _maxOkAge;

        public int Submitted => _submitted;
        public int Written => Volatile.Read(ref _written);
        public int InFlight => _inFlight.Count;
        public Exception Error => _error;
        public bool Drained => _submitted >= _total && _inFlight.Count == 0;

        /// <summary>Bytes in one frame as ffmpeg's yuv420p rawvideo input expects them.</summary>
        public static int StreamBytes(int width, int height) => width * height * 3 / 2;

        /// <summary>Bytes held per frame on the GPU and in native memory (stream plus padding).</summary>
        public static int BufferBytes(int width, int height)
        {
            Dims(width, height, out int tw, out int th);
            return tw * th * 4;
        }

        // The stream is laid out four bytes per texel, Wt wide, as many rows as it takes.
        static void Dims(int width, int height, out int texW, out int texH)
        {
            int texels = (StreamBytes(width, height) + 3) / 4;
            texW = (width + 3) / 4;
            texH = (texels + texW - 1) / texW;
        }

        /// <param name="shared">The camera target the scene is rendered into.</param>
        /// <param name="pack">Material using Hidden/JANOARG/I420Pack.</param>
        /// <param name="bgra">True where ARGB32 is BGRA in memory (D3D, Metal).</param>
        /// <param name="flipRows">True where the readback is top-down rather than bottom-up.</param>
        /// <param name="renderScene">Updates the scene to frame idx and draws it into <paramref name="shared"/>.</param>
        public FramePipeline(int width, int height, int totalFrames, int poolSize, int maxInFlight,
                             RenderTexture shared, Material pack, bool bgra, bool flipRows,
                             Stream sink, Action<int> renderScene)
        {
            if (width % 2 != 0 || height % 2 != 0) throw new ArgumentException("I420 needs even dimensions");
            if (poolSize <= maxInFlight) poolSize = maxInFlight + 1;

            Dims(width, height, out _texW, out _texH);
            _streamBytes = StreamBytes(width, height);
            _total = totalFrames; _maxInFlight = maxInFlight; _bgra = bgra;
            _shared = shared; _pack = pack; _sink = sink; _renderScene = renderScene;

            _pack.SetVector("_Dim", new Vector4(width, height, _texW, _texH));
            _pack.SetVector("_Opts", new Vector4(flipRows ? 1f : 0f, bgra ? 1f : 0f, 0f, 0f));

            int bufferBytes = _texW * _texH * 4;
            _all = new Frame[poolSize];
            for (int i = 0; i < poolSize; i++)
            {
                var rt = new RenderTexture(_texW, _texH, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear)
                {
                    filterMode = FilterMode.Point,
                    useMipMap = false,
                    autoGenerateMips = false,
                };
                rt.Create();

                _all[i] = new Frame
                {
                    Packed = rt,
                    Bytes = new NativeArray<byte>(bufferBytes, Allocator.Persistent, NativeArrayOptions.UninitializedMemory),
                };
                _free.Enqueue(_all[i]);
            }

            _writer = new Thread(WriterLoop) { IsBackground = true, Name = "FFmpeg pipe writer" };
            _writer.Start();
        }

        void WriterLoop()
        {
            try
            {
                foreach (var f in _toWrite.GetConsumingEnumerable())
                {
                    _sink.Write(f.Bytes.AsReadOnlySpan().Slice(0, _streamBytes));
                    Interlocked.Increment(ref _written);
                    _free.Enqueue(f);
                }
                _sink.Close(); // EOF for ffmpeg
            }
            catch (Exception e)
            {
                _error = e;
            }
        }

        /// <summary>Main thread. Renders and issues the next frame if the pipeline has room.</summary>
        public bool TrySubmitNext()
        {
            if (_submitted >= _total || _inFlight.Count >= _maxInFlight) return false;
            if (!_free.TryDequeue(out var f)) return false;

            f.Index = _submitted;
            f.Retries = 0;
            f.Ready = false;

            _renderScene(f.Index);
            Graphics.Blit(_shared, f.Packed, _pack);

            // Blit leaves its destination bound as the active render target. Release it
            // so the readback is not requested against a target that is still bound.
            RenderTexture.active = null;

            f.SubmitFrame = Time.frameCount;
            f.SubmitTime = Time.realtimeSinceStartup;
            f.SubmitContext = f.Index < ContextFrames ? DescribeSubmit(f) : null;

            Request(f);

            _inFlight.Enqueue(f);
            _submitted++;
            return true;
        }

        string DescribeSubmit(Frame f)
        {
            var sb = new StringBuilder();
            sb.Append($"frame {f.Index} submitted at unity frame {f.SubmitFrame}, t={f.SubmitTime:F3}s, ");
            sb.Append($"active RT={(RenderTexture.active ? RenderTexture.active.name : "null")}, ");
            sb.Append($"packed={f.Packed.width}x{f.Packed.height} {f.Packed.graphicsFormat} created={f.Packed.IsCreated()}, ");
            sb.Append($"inFlight={_inFlight.Count}, free={_free.Count}, async={UseAsync}\n");
            sb.Append(StackTraceUtility.ExtractStackTrace());
            return sb.ToString();
        }

        void Request(Frame f)
        {
            if (UseAsync) f.Req = AsyncGPUReadback.Request(f.Packed, 0);
            else ReadSync(f);
        }

        // The packed target still holds the finished frame, so a sync read never needs
        // a re-render.
        void ReadSync(Frame f)
        {
            _syncTex ??= new Texture2D(_texW, _texH, TextureFormat.RGBA32, false, true);

            var prev = RenderTexture.active;
            try
            {
                RenderTexture.active = f.Packed;
                _syncTex.ReadPixels(new Rect(0, 0, _texW, _texH), 0, 0);
            }
            finally { RenderTexture.active = prev; }

            NativeArray<byte> raw = _syncTex.GetRawTextureData<byte>();
            if (_bgra)
            {
                // ReadPixels hands back RGBA-ordered bytes, while the stream was packed
                // for BGRA memory order, so swap the channels back.
                for (int i = 0; i < raw.Length; i += 4)
                {
                    f.Bytes[i]     = raw[i + 2];
                    f.Bytes[i + 1] = raw[i + 1];
                    f.Bytes[i + 2] = raw[i];
                    f.Bytes[i + 3] = raw[i + 3];
                }
            }
            else NativeArray<byte>.Copy(raw, f.Bytes);

            f.Ready = true;
        }

        /// <summary>Main thread. Hands landed frames to the writer, strictly in order.</summary>
        public void Poll()
        {
            while (_inFlight.Count > 0)
            {
                var f = _inFlight.Peek();

                if (!f.Ready)
                {
                    if (!f.Req.done) return;

                    int age = Time.frameCount - f.SubmitFrame;

                    if (f.Req.hasError)
                    {
                        AsyncFailures++;
                        FailuresByAttempt[Mathf.Min(f.Retries, 2)]++;
                        if (age < _minFailAge) _minFailAge = age;
                        if (age > _maxFailAge) _maxFailAge = age;
                        LogFailure(f, age);

                        if (f.Retries < 2)
                        {
                            f.Retries++;
                            f.SubmitFrame = Time.frameCount;
                            f.SubmitTime = Time.realtimeSinceStartup;
                            Request(f);   // same packed target, still holding the frame
                            continue;
                        }

                        Debug.LogWarning($"Async GPU readback failed for frame {f.Index} (request {f.Req.width}x{f.Req.height} layers={f.Req.layerCount}, device={SystemInfo.graphicsDeviceType}); reading it synchronously.");
                        ReadSync(f);
                        SyncFallbacks++;
                        if (++_consecutiveFallbacks >= 4 && UseAsync)
                        {
                            UseAsync = false;
                            Debug.LogWarning("Async readback failed repeatedly; using synchronous readback for the rest of this render.");
                        }
                    }
                    else
                    {
                        _consecutiveFallbacks = 0;
                        if (age < _minOkAge) _minOkAge = age;
                        if (age > _maxOkAge) _maxOkAge = age;
                        if (f.Retries > 0 && _failureLogs < VerboseFailureLogs)
                            Debug.Log($"Async readback for frame {f.Index} succeeded on retry {f.Retries} ({f.Req.width}x{f.Req.height}, {age} unity frame(s) after the request).");

                        // The request's buffer is only valid while the request is, so
                        // the frame is copied out here, on the main thread.
                        NativeArray<byte> data = f.Req.GetData<byte>();
                        if (data.Length != f.Bytes.Length)
                            throw new InvalidOperationException($"Readback returned {data.Length} bytes, expected {f.Bytes.Length}.");
                        NativeArray<byte>.Copy(data, f.Bytes);
                    }
                }

                _inFlight.Dequeue();
                _toWrite.Add(f);
            }
        }

        // Logs the first few failures in full: what the request reported, what state the
        // target and pipeline were in, and where the request was issued from.
        void LogFailure(Frame f, int age)
        {
            if (_failureLogs >= VerboseFailureLogs) return;
            _failureLogs++;

            var r = f.Req;
            var sb = new StringBuilder();
            sb.Append($"Async readback failure #{_failureLogs}: frame {f.Index}, attempt {f.Retries + 1}/3, ");
            sb.Append($"request {r.width}x{r.height} depth={r.depth} layers={r.layerCount}, ");
            sb.Append($"done={r.done} hasError={r.hasError}, ");
            sb.Append($"expected {_texW}x{_texH}, packed {f.Packed.width}x{f.Packed.height} {f.Packed.graphicsFormat} created={f.Packed.IsCreated()}, ");
            sb.Append($"age={age} unity frame(s) / {(Time.realtimeSinceStartup - f.SubmitTime) * 1000f:F1} ms, ");
            sb.Append($"active RT={(RenderTexture.active ? RenderTexture.active.name : "null")}, ");
            sb.Append($"inFlight={_inFlight.Count}, free={_free.Count}, submitted={_submitted}, written={Written}, ");
            sb.Append($"device={SystemInfo.graphicsDeviceType}, asyncSupported={SystemInfo.supportsAsyncGPUReadback}, ");
            sb.Append($"unity frame={Time.frameCount}\n");
            sb.Append("Detected in:\n").Append(StackTraceUtility.ExtractStackTrace());
            if (f.SubmitContext != null) sb.Append("\nIssued from:\n").Append(f.SubmitContext);
            Debug.LogWarning(sb.ToString());
        }

        /// <summary>Call once everything is submitted and polled. Blocks until the pipe is closed.</summary>
        public void Finish()
        {
            _toWrite.CompleteAdding();
            _writer.Join();
        }

        public string Summary() =>
            $"FramePipeline: {Written}/{_total} written, asyncFailures={AsyncFailures}, syncFallbacks={SyncFallbacks}, async={UseAsync}, " +
            $"failuresByAttempt=[{FailuresByAttempt[0]},{FailuresByAttempt[1]},{FailuresByAttempt[2]}], " +
            $"failAgeFrames={Range(_minFailAge, _maxFailAge)}, okAgeFrames={Range(_minOkAge, _maxOkAge)}";

        static string Range(int min, int max) => min == int.MaxValue ? "n/a" : $"{min}..{max}";

        /// <summary>Kill ffmpeg first, so a writer blocked on the pipe throws and exits.</summary>
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            _toWrite.CompleteAdding();
            bool joined = _writer.Join(2000);

            // Unity may still be writing into the request buffers it handed out.
            AsyncGPUReadback.WaitAllRequests();

            if (_syncTex) UnityEngine.Object.Destroy(_syncTex);
            foreach (var f in _all)
            {
                if (f.Packed)
                {
                    f.Packed.Release();
                    UnityEngine.Object.Destroy(f.Packed);
                }
                // If the writer is somehow still alive, leaking beats a use-after-free.
                if (joined && f.Bytes.IsCreated) f.Bytes.Dispose();
            }
        }
    }
}
