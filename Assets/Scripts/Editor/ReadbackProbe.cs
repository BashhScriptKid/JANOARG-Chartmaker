using System;
using System.Threading;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEditor;

/// <summary>
/// Throwaway probe for the two things the reader-thread pipeline relies on:
///
///  1. AsyncGPUReadback.RequestIntoNativeArray accepts a NativeArray&lt;byte&gt; sized
///     for a three byte format, and the payload survives being read later.
///  2. A render target can be drawn into again while a readback of it is still in
///     flight, and the payload still holds the frame the readback was taken of.
///
/// Run with -executeMethod ReadbackProbe.Run and no -nographics, so there is a
/// graphics device to read back from.
/// </summary>
public static class ReadbackProbe
{
    static RenderTexture MakeRT(int w, int h, Color c, out Camera cam, out GameObject go)
    {
        var rt = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
        rt.Create();

        go = new GameObject("probe cam");
        cam = go.AddComponent<Camera>();
        cam.targetTexture = rt;
        cam.clearFlags = CameraClearFlags.SolidColor;
        cam.backgroundColor = c;
        cam.rect = new Rect(0, 0, w, h);

        return rt;
    }


    static void Check(string label, RenderTexture rt, Camera cam)
    {
        int W = rt.width, H = rt.height;
        int failures = 0;
        int total = 0;

        for (int i = 0; i < 32; i++)
        {
            cam.Render();

            var payload = new NativeArray<byte>(W * H * 3, Allocator.Persistent, NativeArrayOptions.UninitializedMemory);
            var req = AsyncGPUReadback.RequestIntoNativeArray(ref payload, rt, 0);
            req.WaitForCompletion();
            total++;
            if (req.hasError) failures++;
            payload.Dispose();
        }

        Debug.Log($"PROBE {label}: {failures}/{total} failures ({W}x{H} sRGB {rt.format})");
    }


    public static void Run3()
    {
        Debug.Log($"PROBE supportsAsyncGPUReadback={SystemInfo.supportsAsyncGPUReadback}");
        Debug.Log($"PROBE graphicsDeviceType={SystemInfo.graphicsDeviceType}");
        Debug.Log($"PROBE graphicsMemorySize={SystemInfo.graphicsMemorySize}MB");
        Debug.Log($"PROBE maxTextureSize={SystemInfo.maxTextureSize}");
        Debug.Log($"PROBE npotSupport={SystemInfo.npotSupport}");

        EditorApplication.Exit(0);
    }

    public static void Run2()
    {
        int w = 1920, h = 1080;

        var rt = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
        rt.Create();

        var go = new GameObject("probe cam");
        var cam = go.AddComponent<Camera>();
        cam.targetTexture = rt;
        cam.clearFlags = CameraClearFlags.SolidColor;
        cam.backgroundColor = new Color(0.3f, 0.4f, 0.5f);
        cam.rect = new Rect(0, 0, w, h);

        Check("first pass", rt, cam);

        // Once more after the first pass, to see if it is intermittent.
        Check("second pass", rt, cam);

        UnityEngine.Object.DestroyImmediate(go);
        rt.Release();

        EditorApplication.Exit(0);
    }

    public static void Run()
    {
        const int W = 64, H = 64;
        const int FRAME = W * H * 3;

        int failures = 0;

        // --- 1. RequestIntoNativeArray with a byte array for a 3 byte format ---
        var rtA = MakeRT(W, H, new Color(0.25f, 0.5f, 0.75f), out var camA, out var goA);
        camA.Render();

        var payload = new NativeArray<byte>(FRAME, Allocator.Persistent, NativeArrayOptions.UninitializedMemory);
        var req = AsyncGPUReadback.RequestIntoNativeArray(ref payload, rtA, 0);
        req.WaitForCompletion();

        Debug.Log($"PROBE requestIntoNativeArray: hasError={req.hasError} len={payload.Length}");

        if (req.hasError)
        {
            Debug.Log("PROBE FAIL: the request into a native array was rejected.");
            failures++;
        }
        else
        {
            var p = payload.ToArray();
            Debug.Log($"PROBE payload first px = {p[0]},{p[1]},{p[2]}  last px = {p[p.Length - 3]},{p[p.Length - 2]},{p[p.Length - 1]}");

            bool uniform = true;
            for (int i = 0; i < p.Length; i += 3)
                if (p[i] != p[0] || p[i + 1] != p[1] || p[i + 2] != p[2]) { uniform = false; break; }

            Debug.Log($"PROBE payload uniform = {uniform}");

            if (!uniform) { Debug.Log("PROBE FAIL: the payload is not the flat colour that was drawn."); failures++; }
        }

        // --- 2. A target drawn into again while its readback is still in flight ---
        var rtB = MakeRT(W, H, new Color(0.9f, 0.1f, 0.1f), out var camB, out var goB);

        var slotA = new NativeArray<byte>(FRAME, Allocator.Persistent, NativeArrayOptions.UninitializedMemory);
        var slotB = new NativeArray<byte>(FRAME, Allocator.Persistent, NativeArrayOptions.UninitializedMemory);
        var slotC = new NativeArray<byte>(FRAME, Allocator.Persistent, NativeArrayOptions.UninitializedMemory);

        // Blue into A, then green into B, then yellow back into A -- all three
        // readbacks are still in flight when A is drawn into a second time.
        camA.backgroundColor = new Color(0f, 0f, 1f);
        camA.Render();
        var reqA = AsyncGPUReadback.RequestIntoNativeArray(ref slotA, rtA, 0);

        camB.backgroundColor = new Color(0f, 1f, 0f);
        camB.Render();
        var reqB = AsyncGPUReadback.RequestIntoNativeArray(ref slotB, rtB, 0);

        camA.backgroundColor = new Color(1f, 1f, 0f);
        camA.Render();
        var reqC = AsyncGPUReadback.RequestIntoNativeArray(ref slotC, rtA, 0);

        reqA.WaitForCompletion();
        reqB.WaitForCompletion();
        reqC.WaitForCompletion();

        var a = slotA.ToArray();
        var c = slotC.ToArray();

        Debug.Log($"PROBE target reuse: first draw into A = {a[0]},{a[1]},{a[2]} (want 0,0,255)");
        Debug.Log($"PROBE target reuse: second draw into A = {c[0]},{c[1]},{c[2]} (want 255,255,0)");

        bool aIsBlue = a[2] > 200 && a[0] < 60;
        bool cIsYellow = c[0] > 200 && c[1] > 200 && c[2] < 60;

        if (!aIsBlue) { Debug.Log("PROBE FAIL: the readback of A picked up the frame that replaced it."); failures++; }
        if (!cIsYellow) { Debug.Log("PROBE FAIL: the second readback of A is wrong."); failures++; }

        // --- 3. Copying the payload out from a worker thread ---
        var slotD = new NativeArray<byte>(FRAME, Allocator.Persistent, NativeArrayOptions.UninitializedMemory);
        var reqD = AsyncGPUReadback.RequestIntoNativeArray(ref slotD, rtB, 0);

        var scratch = new byte[FRAME];
        Exception workerError = null;
        bool workerOk = false;

        // The render thread polls the completion flag -- it is main thread only --
        // and the reader thread copies the payload out once it has landed.
        reqD.WaitForCompletion();

        var worker = new Thread(() =>
        {
            try
            {
                // Exactly what the reader thread does.
                NativeArray<byte>.Copy(slotD, scratch, FRAME);

                workerOk = scratch[0] == 0 && scratch[1] == 255 && scratch[2] == 0;
                Debug.Log($"PROBE worker copy = {scratch[0]},{scratch[1]},{scratch[2]} (want 0,255,0)");
            }
            catch (Exception e)
            {
                workerError = e;
            }
        });

        worker.Start();
        worker.Join();

        Debug.Log($"PROBE worker thread: ok={workerOk} error={workerError?.GetType().Name ?? "none"}");

        if (workerError != null) Debug.Log("PROBE worker error: " + workerError.Message);
        if (!workerOk) { Debug.Log("PROBE FAIL: the worker thread could not read the payload."); failures++; }

        payload.Dispose(); slotA.Dispose(); slotB.Dispose(); slotC.Dispose(); slotD.Dispose();
        rtA.Release(); rtB.Release();
        UnityEngine.Object.DestroyImmediate(goA);
        UnityEngine.Object.DestroyImmediate(goB);

        Debug.Log(failures == 0 ? "PROBE ALL OK" : $"PROBE {failures} FAILURE(S)");
        EditorApplication.Exit(failures == 0 ? 0 : 2);
    }
}
