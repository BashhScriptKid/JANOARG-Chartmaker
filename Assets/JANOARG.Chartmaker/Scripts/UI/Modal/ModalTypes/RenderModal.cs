using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using JANOARG.Chartmaker.Behaviors.Chartmaker;
using JANOARG.Chartmaker.Data;
using JANOARG.Chartmaker.UI.ContextMenu;
using JANOARG.Chartmaker.UI.Form;
using JANOARG.Chartmaker.UI.Form.FormTypes;
using JANOARG.Shared.Data.ChartInfo;
using JANOARG.Shared.Utils.Animation;
using JANOARG.Chartmaker.Utils;
using TMPro;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.UI;
using Random = UnityEngine.Random;
using UnityEditor;

namespace JANOARG.Chartmaker.UI.Modal.ModalTypes
{
    public class RenderModal : Modal
    {
        public static RenderModal main;
        public        RenderPrefs Prefs = new();
        public        bool        PrefsDirty;
        [Space]
        public string OutputPath;
        public Vector2 TimeRange;

        [Space]
        public RectTransform FormHolder;
        public VerticalLayoutGroup FormHolderLayout;
        public RectTransform FormCompoundField;
        [Space]
        public RectTransform VisualizerHolder;
        public RectTransform VisualizerScreenArea;
        public RectTransform VisualizerSafeArea;

        [Space]
        public RectTransform FFmpegFieldHolder;
        [Space]
        public GameObject FFmpegDisclaimer;
        public TMP_Text FFmpegDisclaimerDownloadText;
    
        [NonSerialized] private string FFmpegDownloadLink;
    
        public GameObject BusyDisclaimer;
        public TMP_Text   BusyLabel;

        [Space]
        public bool IsAnimating;

        string FFmpegVersion;
        Process FFmpegProcess;

        // I'm not gonna make 3 different enums for this
        enum MediaFormat
        {
            // File Formats
            mp4,
            webm,
            mkv,
            mov,
            flv,

            // Video encodings
            h264,
            h265,
            vp8,
            vp9,
            av1,

            // Audio encodings
            aac,
            mp3,
            vorbis,
            opus,
            alac,
            pcm

        }

        // Encoders expose wildly different preset scales (named strings, p1-p7,
        // numeric 0-13, ...) under different flag names (-preset, -cpu-used, -quality,
        // -speed). This collapses all of that down to one fixed scale for the UI;
        // each RenderFormatItem maps these 5 steps onto whatever its own encoder
        // actually accepts.
        public enum EncoderSpeed
        {
            Fastest,
            Fast,
            Balanced,
            Slow,
            Slowest
        }

        struct RenderFormatItem
        {
            public MediaFormat Format;
            public string FfmpegArg;
            public string Description;
            public MediaFormat[] Compatibility;
            public string PresetArg;                            // null => encoder has no speed control
            public Dictionary<EncoderSpeed, string> Presets;
        }
        
        private readonly Dictionary<MediaFormat, string> _formatDisplayNames = new()
        {
            { MediaFormat.mp4,    "MP4 (.mp4)" },
            { MediaFormat.webm,   "WebM (.webm)" },
            { MediaFormat.mkv,    "Matroska (.mkv)" },
            { MediaFormat.mov,    "QuickTime (.mov)" },
            // { MediaFormat.flv,    "Flash (.flv)" },
        };
        private readonly Dictionary<MediaFormat, string> _encodingDisplayNames = new()
        {
            { MediaFormat.h264,   "H.264/AVC" },
            { MediaFormat.h265,   "H.265/HEVC" },
            { MediaFormat.vp8,    "VP8" },
            { MediaFormat.vp9,    "VP9" },
            { MediaFormat.av1,    "AV1" },

            { MediaFormat.aac,    "AAC" },
            { MediaFormat.mp3,    "MP3" },
            { MediaFormat.vorbis, "Vorbis" },
            { MediaFormat.opus,   "Opus" },
            { MediaFormat.alac,   "Apple Lossless" },
            { MediaFormat.pcm,    "PCM" },
        };

        // Shared per-scale preset tables, reused across encoders that share the
        // same underlying -preset/-cpu-used/etc. naming scheme.
        private static readonly Dictionary<EncoderSpeed, string> _x26xPresets = new()
        {
            { EncoderSpeed.Fastest,  "ultrafast" },
            { EncoderSpeed.Fast,     "faster" },
            { EncoderSpeed.Balanced, "medium" },
            { EncoderSpeed.Slow,     "slow" },
            { EncoderSpeed.Slowest,  "veryslow" },
        };
        private static readonly Dictionary<EncoderSpeed, string> _nvencPresets = new()
        {
            { EncoderSpeed.Fastest,  "p1" },
            { EncoderSpeed.Fast,     "p2" },
            { EncoderSpeed.Balanced, "p4" },
            { EncoderSpeed.Slow,     "p6" },
            { EncoderSpeed.Slowest,  "p7" },
        };
        private static readonly Dictionary<EncoderSpeed, string> _qsvPresets = new()
        {
            { EncoderSpeed.Fastest,  "veryfast" },
            { EncoderSpeed.Fast,     "fast" },
            { EncoderSpeed.Balanced, "medium" },
            { EncoderSpeed.Slow,     "slow" },
            { EncoderSpeed.Slowest,  "veryslow" },
        };
        private static readonly Dictionary<EncoderSpeed, string> _amfPresets = new()
        {
            { EncoderSpeed.Fastest,  "speed" },
            { EncoderSpeed.Fast,     "speed" },
            { EncoderSpeed.Balanced, "balanced" },
            { EncoderSpeed.Slow,     "quality" },
            { EncoderSpeed.Slowest,  "quality" },
        };
        private static readonly Dictionary<EncoderSpeed, string> _vpxPresets = new()
        {
            { EncoderSpeed.Fastest,  "5" },
            { EncoderSpeed.Fast,     "4" },
            { EncoderSpeed.Balanced, "2" },
            { EncoderSpeed.Slow,     "1" },
            { EncoderSpeed.Slowest,  "0" },
        };
        private static readonly Dictionary<EncoderSpeed, string> _aomCpuUsedPresets = new()
        {
            { EncoderSpeed.Fastest,  "8" },
            { EncoderSpeed.Fast,     "6" },
            { EncoderSpeed.Balanced, "4" },
            { EncoderSpeed.Slow,     "2" },
            { EncoderSpeed.Slowest,  "0" },
        };
        private static readonly Dictionary<EncoderSpeed, string> _rav1ePresets = new()
        {
            { EncoderSpeed.Fastest,  "10" },
            { EncoderSpeed.Fast,     "8" },
            { EncoderSpeed.Balanced, "5" },
            { EncoderSpeed.Slow,     "2" },
            { EncoderSpeed.Slowest,  "0" },
        };
        private static readonly Dictionary<EncoderSpeed, string> _svtav1Presets = new()
        {
            { EncoderSpeed.Fastest,  "12" },
            { EncoderSpeed.Fast,     "10" },
            { EncoderSpeed.Balanced, "6" },
            { EncoderSpeed.Slow,     "3" },
            { EncoderSpeed.Slowest,  "0" },
        };

        private readonly RenderFormatItem[] _VideoEncoders =
        {
            // H.264
            new() {
                Format = MediaFormat.h264,
                FfmpegArg = "libx264",
                Description = "Software",
                Compatibility = new[] { MediaFormat.mp4, MediaFormat.mkv, MediaFormat.mov, MediaFormat.flv },
                PresetArg = "-preset", Presets = _x26xPresets
            },
            new() {
                Format = MediaFormat.h264,
                FfmpegArg = "h264_amf",
                Description = "AMD",
                Compatibility = new[] { MediaFormat.mp4, MediaFormat.mkv, MediaFormat.mov, MediaFormat.flv },
                PresetArg = "-quality", Presets = _amfPresets
            },
            new() {
                Format = MediaFormat.h264,
                FfmpegArg = "h264_nvenc",
                Description = "NVIDIA",
                Compatibility = new[] { MediaFormat.mp4, MediaFormat.mkv, MediaFormat.mov, MediaFormat.flv },
                PresetArg = "-preset", Presets = _nvencPresets
            },
            new() {
                Format = MediaFormat.h264,
                FfmpegArg = "h264_qsv",
                Description = "Intel QSV",
                Compatibility = new[] { MediaFormat.mp4, MediaFormat.mkv, MediaFormat.mov, MediaFormat.flv },
                PresetArg = "-preset", Presets = _qsvPresets
            },
            new() {
                Format = MediaFormat.h264,
                FfmpegArg = "h264_vulkan",
                Description = "Vulkan",
                Compatibility = new[] { MediaFormat.mp4, MediaFormat.mkv, MediaFormat.mov }
            },
            new() {
                Format = MediaFormat.h264,
                FfmpegArg = "h264_vaapi",
                Description = "VA-API",
                Compatibility = new[] { MediaFormat.mp4, MediaFormat.mkv, MediaFormat.mov }
            },
            new() {
                Format = MediaFormat.h264,
                FfmpegArg = "h264",
                Description = "Legacy",
                Compatibility = new[] { MediaFormat.mp4, MediaFormat.mkv, MediaFormat.mov, MediaFormat.flv }
            },

            // H.265
            new() {
                Format = MediaFormat.h265,
                FfmpegArg = "libx265",
                Description = "Software",
                Compatibility = new[] { MediaFormat.mp4, MediaFormat.mkv, MediaFormat.mov },
                PresetArg = "-preset", Presets = _x26xPresets
            },
            new() {
                Format = MediaFormat.h265,
                FfmpegArg = "hevc_amf",
                Description = "AMD",
                Compatibility = new[] { MediaFormat.mp4, MediaFormat.mkv, MediaFormat.mov },
                PresetArg = "-quality", Presets = _amfPresets
            },
            new() {
                Format = MediaFormat.h265,
                FfmpegArg = "hevc_nvenc",
                Description = "NVIDIA",
                Compatibility = new[] { MediaFormat.mp4, MediaFormat.mkv, MediaFormat.mov },
                PresetArg = "-preset", Presets = _nvencPresets
            },
            new() {
                Format = MediaFormat.h265,
                FfmpegArg = "hevc_qsv",
                Description = "Intel QSV",
                Compatibility = new[] { MediaFormat.mp4, MediaFormat.mkv, MediaFormat.mov },
                PresetArg = "-preset", Presets = _qsvPresets
            },

            // VPX
            new() {
                Format = MediaFormat.vp8,
                FfmpegArg = "libvpx",
                Description = "Software",
                Compatibility = new[] { MediaFormat.webm, MediaFormat.mkv },
                PresetArg = "-cpu-used", Presets = _vpxPresets
            },
            new() {
                Format = MediaFormat.vp8,
                FfmpegArg = "vp8_vaapi",
                Description = "VA-API",
                Compatibility = new[] { MediaFormat.webm, MediaFormat.mkv }
            },
            new() {
                Format = MediaFormat.vp8,
                FfmpegArg = "vp8",
                Description = "Legacy",
                Compatibility = new[] { MediaFormat.webm, MediaFormat.mkv }
            },

            new() {
                Format = MediaFormat.vp9,
                FfmpegArg = "libvpx-vp9",
                Description = "Software",
                Compatibility = new[] { MediaFormat.webm, MediaFormat.mkv },
                PresetArg = "-cpu-used", Presets = _aomCpuUsedPresets
            },
            new() {
                Format = MediaFormat.vp9,
                FfmpegArg = "vp9_vaapi",
                Description = "VA-API",
                Compatibility = new[] { MediaFormat.webm, MediaFormat.mkv }
            },
            new() {
                Format = MediaFormat.vp9,
                FfmpegArg = "vp9_qsv",
                Description = "Intel QSV",
                Compatibility = new[] { MediaFormat.webm, MediaFormat.mkv },
                PresetArg = "-preset", Presets = _qsvPresets
            },
            new() {
                Format = MediaFormat.vp9,
                FfmpegArg = "vp9",
                Description = "Legacy",
                Compatibility = new[] { MediaFormat.webm, MediaFormat.mkv }
            },

            // AV1
            new() {
                Format = MediaFormat.av1,
                FfmpegArg = "libaom-av1",
                Description = "AOMedia",
                Compatibility = new[] { MediaFormat.webm, MediaFormat.mkv, MediaFormat.mp4 },
                PresetArg = "-cpu-used", Presets = _aomCpuUsedPresets
            },
            new() {
                Format = MediaFormat.av1,
                FfmpegArg = "librav1e",
                Description = "rav1e",
                Compatibility = new[] { MediaFormat.webm, MediaFormat.mkv, MediaFormat.mp4 },
                PresetArg = "-speed", Presets = _rav1ePresets
            },
            new() {
                Format = MediaFormat.av1,
                FfmpegArg = "libsvtav1",
                Description = "SVT",
                Compatibility = new[] { MediaFormat.webm, MediaFormat.mkv , MediaFormat.mp4},
                PresetArg = "-preset", Presets = _svtav1Presets
            },
            new() {
                Format = MediaFormat.av1,
                FfmpegArg = "av1_nvenc",
                Description = "NVIDIA",
                Compatibility = new[] { MediaFormat.webm, MediaFormat.mkv , MediaFormat.mp4},
                PresetArg = "-preset", Presets = _nvencPresets
            },
            new() {
                Format = MediaFormat.av1,
                FfmpegArg = "av1_qsv",
                Description = "Intel QSV",
                Compatibility = new[] { MediaFormat.webm, MediaFormat.mkv , MediaFormat.mp4},
                PresetArg = "-preset", Presets = _qsvPresets
            },
            new() {
                Format = MediaFormat.av1,
                FfmpegArg = "av1_amf",
                Description = "AMD",
                Compatibility = new[] { MediaFormat.webm, MediaFormat.mkv , MediaFormat.mp4},
                PresetArg = "-quality", Presets = _amfPresets
            },
            new() {
                Format = MediaFormat.av1,
                FfmpegArg = "av1_vaapi",
                Description = "VA-API",
                Compatibility = new[] { MediaFormat.webm, MediaFormat.mkv , MediaFormat.mp4}
            }
        };

        
        private readonly RenderFormatItem[] _AudioEncoders = 
        {
            // AAC
            new() {
                Format = MediaFormat.aac,
                FfmpegArg = "aac",
                Description = "Software",
                Compatibility = new[] { MediaFormat.mp4, MediaFormat.mov, MediaFormat.mkv }
            },

            // MPEG
            new() {
                Format = MediaFormat.mp3,
                FfmpegArg = "mp3",
                Description = "Software",
                Compatibility = new[] { MediaFormat.mp4, MediaFormat.mkv }
            },
            
            // Opus
            new() {
                Format = MediaFormat.opus,
                FfmpegArg = "libopus",
                Description = "Software",
                Compatibility = new[] { MediaFormat.webm, MediaFormat.mkv, MediaFormat.mp4 }
            },
            new() {
                Format = MediaFormat.opus,
                FfmpegArg = "opus",
                Description = "Legacy",
                Compatibility = new[] { MediaFormat.webm, MediaFormat.mkv, MediaFormat.mp4 }
            },
            
            // Vorbis
            new() {
                Format = MediaFormat.vorbis,
                FfmpegArg = "libvorbis",
                Description = "Software",
                Compatibility = new[] { MediaFormat.webm, MediaFormat.mkv }
            },
            new() {
                Format = MediaFormat.vorbis,
                FfmpegArg = "vorbis",
                Description = "Legacy",
                Compatibility = new[] { MediaFormat.webm, MediaFormat.mkv }
            },
            
            // Apple
            new() {
                Format = MediaFormat.alac,
                FfmpegArg = "alac",
                Description = "Software",
                Compatibility = new[] { MediaFormat.mov, MediaFormat.mp4 }
            },
            
            // PCM variants
            new() {
                Format = MediaFormat.pcm,
                FfmpegArg = "pcm_s8",
                Description = "8-bit Signed",
                Compatibility = new[] { MediaFormat.mkv, MediaFormat.mov }
            },
            new() {
                Format = MediaFormat.pcm,
                FfmpegArg = "pcm_s16le",
                Description = "16-bit Signed Little Endian",
                Compatibility = new[] { MediaFormat.mkv, MediaFormat.mov }
            },
            new() {
                Format = MediaFormat.pcm,
                FfmpegArg = "pcm_s24le",
                Description = "24-bit Signed Little Endian",
                Compatibility = new[] { MediaFormat.mkv, MediaFormat.mov }
            },
            new() {
                Format = MediaFormat.pcm,
                FfmpegArg = "pcm_s32le",
                Description = "32-bit Signed Little Endian",
                Compatibility = new[] { MediaFormat.mkv, MediaFormat.mov }
            },
            new() {
                Format = MediaFormat.pcm,
                FfmpegArg = "pcm_s64le",
                Description = "64-bit Signed Little Endian",
                Compatibility = new[] { MediaFormat.mkv }
            },
            new() {
                Format = MediaFormat.pcm,
                FfmpegArg = "pcm_vidc",
                Description = "Archimedes VIDC",
                Compatibility = new[] { MediaFormat.mkv }
            },
            new() {
                Format = MediaFormat.pcm,
                FfmpegArg = "pcm_alaw",
                Description = "A-law",
                Compatibility = new[] { MediaFormat.mkv }
            },
            new() {
                Format = MediaFormat.pcm,
                FfmpegArg = "pcm_mulaw",
                Description = "Mu-law",
                Compatibility = new[] { MediaFormat.mkv }
            }
        };

        private Camera _Camera;

        Transform _LoaderParent;
        int       _LoaderSibling;


        Vector2 GetCRFRange(MediaFormat format) => format switch
        {
            // x/h.264 typical range
            MediaFormat.h264  => new Vector2(51, 18),
            MediaFormat.h265  => new Vector2(51, 18),
            MediaFormat.vp8   => new Vector2(63, 4),
            MediaFormat.vp9   => new Vector2(63, 4),
            MediaFormat.av1   => new Vector2(63, 0),
            _ => new Vector2(63, 0),
        };
        

        public void Awake()
        {
            if (main) Close();
            else main = this;
        }

        public void OnDestroy()
        {
            if (FFmpegProcess != null)
            {
                KillFFmpegProcess();
            }
            if (PrefsDirty)
            {
                Prefs.Save(Behaviors.Chartmaker.Chartmaker.PreferencesStorage);
                Behaviors.Chartmaker.Chartmaker.main.StartSavePrefsRoutine();
            }
        }

        private void KillFFmpegProcess()
        {
            if (!FFmpegProcess.HasExited) FFmpegProcess.Kill();
            FFmpegProcess.StandardInput.BaseStream?.Close();
            FFmpegProcess.StandardOutput.BaseStream?.Close();
            FFmpegProcess.StandardError.BaseStream?.Close();
            FFmpegProcess.Dispose();
            FFmpegProcess = null;
        }

        new void Start()
        {
            _Camera = Camera.main;
            base.Start();
            Prefs.Load(Behaviors.Chartmaker.Chartmaker.PreferencesStorage);

            CustomiseFFmpegDisclaimer();

            TimeRange = new(-5, Behaviors.Chartmaker.Chartmaker.main.CurrentSong.Clip.length + 5);
            if (!String.IsNullOrWhiteSpace(Prefs.FFmpegPath))
                CheckFFmpeg();

            InitForm();
        }

        private void CustomiseFFmpegDisclaimer()
        {
            switch (Application.platform)
            {
                case RuntimePlatform.WindowsPlayer:
                case RuntimePlatform.WindowsEditor:
                    FFmpegDisclaimerDownloadText.text = "Download FFmpeg builds for Windows";
                    FFmpegDownloadLink = "https://www.gyan.dev/ffmpeg/builds/";

                    break;
            
                case RuntimePlatform.LinuxPlayer:
                case RuntimePlatform.LinuxEditor:
                    FFmpegDisclaimerDownloadText.text = "Download FFmpeg builds for Linux";
                    FFmpegDownloadLink = "https://www.ffmpeg.org/download.html#build-linux";

                    break;
            
                default:
                    FFmpegDisclaimerDownloadText.text = "Get FFmpeg";
                    FFmpegDownloadLink = "https://www.ffmpeg.org/download.html";

                    break;
            }
        }

        public void UpdateResolutionVisualizer()
        {
            Vector2 size = VisualizerHolder.rect.size;
            size -= Vector2.one * 20;
            float ratio = size.x / size.y;

            float screenRatio = Prefs.Resolution.x / (float)Prefs.Resolution.y;
            if (ratio > screenRatio) size.x = size.y * screenRatio; // x > y
            else size.y = size.x / screenRatio; // y > x
            VisualizerScreenArea.sizeDelta = size;

            float safeRatio = 7 / 4f;
            ratio = size.x / size.y;
            if (ratio > safeRatio) size.x = size.y * safeRatio; // x > y
            else size.y = size.x / safeRatio; // y > x
            VisualizerSafeArea.sizeDelta = size;
        }

        public void InitForm()
        {
            var ffmpeg = Formmaker.main.Spawn<FormEntryFile, string>(
                FFmpegFieldHolder,
                "FFmpeg Path", () => Prefs.FFmpegPath, x =>
                {
                    Prefs.FFmpegPath = x;
                    PrefsDirty = true;

                    CheckFFmpeg();
                }
            );
            ffmpeg.AcceptedTypes = new List<FileModalFileType> {
                new("FFmpeg executable", "exe"),
                new("All files"),
            };
            SpawnForm<FormEntryString, string>("Output", () => OutputPath, x =>
            {
                OutputPath = x;
            });

            // Pre declaration for allowing dropdown item updates
            FormEntryDropdown videoFormatField = null, videoEncoderField = null;
            FormEntryDropdown audioFormatField = null, audioEncoderField = null;
            FormEntryDropdown speedField = null;

            // Helper method to update encoder options
            void UpdateEncoderOptions(FormEntryDropdown formatField, FormEntryDropdown encoderField, RenderFormatItem[] encoders)
            {
                if (!formatField || !encoderField) return;

                formatField.ValidValues.Clear();
                encoderField.ValidValues.Clear();

                List<RenderFormatItem> validEncoders = new();

                foreach (var encoder in encoders)
                {
                    if (encoder.Compatibility.Contains((MediaFormat)Prefs.OutputType))
                    {
                        validEncoders.Add(encoder);
                        if (!formatField.ValidValues.ContainsKey(encoder.Format))
                        {
                            formatField.ValidValues.Add(encoder.Format, _encodingDisplayNames[encoder.Format]);
                        }
                    }
                }

                if (
                    formatField.CurrentValue == null
                    || !formatField.ValidValues.ContainsKey(formatField.CurrentValue)
                )
                {
                    int validIndex = validEncoders.FindIndex(x => x.FfmpegArg == (string)encoderField.CurrentValue);
                    UnityEngine.Debug.Log(validIndex);
                    if (validIndex >= 0)
                    {
                        formatField.CurrentValue = validEncoders[validIndex].Format;
                    }
                    else
                    {
                        formatField.CurrentValue = validEncoders[0].Format;
                    }
                    UnityEngine.Debug.Log(formatField.CurrentValue);
                }

                foreach (var encoder in validEncoders)
                {
                    if (encoder.Format == (MediaFormat)formatField.CurrentValue)
                    {
                        encoderField.ValidValues.Add(encoder.FfmpegArg, encoder.Description);
                    }
                }

                if (
                    encoderField.CurrentValue == null
                    || !encoderField.ValidValues.ContainsKey(encoderField.CurrentValue)
                ) {
                    encoderField.CurrentValue = Array
                        .Find(encoders, x => x.Format == (MediaFormat)formatField.CurrentValue)
                        .FfmpegArg;
                }

                formatField.Reset();
                encoderField.SetValue(encoderField.CurrentValue);
                encoderField.Reset();
            }

            void MakeCompoundField(FormEntryDropdown formatField, FormEntryDropdown encoderField)
            {
                var holder = Instantiate(FormCompoundField, formatField.DropdownButton.transform.parent);
                holder.gameObject.SetActive(true);
                formatField.DropdownButton.transform.SetParent(holder);
                encoderField.DropdownButton.transform.SetParent(holder);
                encoderField.gameObject.SetActive(false);
                
            }



            SpawnForm<FormEntryHeader>("Time");
            var timeField = SpawnForm<FormEntryTimeRange, Vector2>("Range (sec)", () => TimeRange, x =>
            {
                TimeRange = new(x.x, Mathf.Max(x.x, x.y));
            });

            var timeActions = SpawnForm<FormEntryButton>("Set Full Song");
            timeActions.Button.onClick.AddListener(() =>
            {
                timeField.FieldX.text = (-5).ToString();
                timeField.FieldY.text = (Behaviors.Chartmaker.Chartmaker.main.CurrentSong.Clip.length + 5).ToString();
            });




            SpawnForm<FormEntryHeader>("Format");

            FormEntryRange vqualField = null;
            FormEntryFloat vbitrateField = null;
            FormEntryRange crfField = null;

            FormEntryInt abitrateField = null;

            // Create format field
            var formatField = SpawnForm<FormEntryDropdown, object>("File Format", () => Prefs.OutputType, x =>
            {
                Prefs.OutputType = (int)x;
                UpdateEncoderOptions(videoFormatField, videoEncoderField, _VideoEncoders);
                UpdateEncoderOptions(audioFormatField, audioEncoderField, _AudioEncoders);
            }
            );
            // Add format options
            foreach (var (format, displayName) in _formatDisplayNames.Select((kvp, i) => (i, kvp.Value)))
            {
                formatField.ValidValues.Add(format, displayName);
            }
            
            // Create video encoder fields
            videoFormatField = SpawnForm<FormEntryDropdown, object>("Video Encoding", () => videoFormatField.CurrentValue, v => {
                UpdateEncoderOptions(videoFormatField, videoEncoderField, _VideoEncoders);
            });
            videoEncoderField = SpawnForm<FormEntryDropdown, object>("", () => Prefs.VideoEncoder, v => {
                if (Prefs.VideoEncoder == (string)v) return;
                PrefsDirty = true;
                Prefs.VideoEncoder = (string)v;

                RenderFormatItem encoder = Array.Find(_VideoEncoders, x => x.FfmpegArg == Prefs.VideoEncoder);

                Vector2 encoderCrfRange = GetCRFRange(encoder.Format);
                crfField!.Range.minValue = Mathf.Min(encoderCrfRange.x, encoderCrfRange.y);
                crfField!.Range.maxValue = Mathf.Max(encoderCrfRange.x, encoderCrfRange.y);
                crfField!.SetValue(Mathf.Clamp(crfField.CurrentValue, crfField.Range.minValue, crfField.Range.maxValue));

                speedField!.gameObject.SetActive(encoder.PresetArg != null);
            });
            videoEncoderField.CurrentValue = Prefs.VideoEncoder; // Initialize valud for encoder update method;
            MakeCompoundField(videoFormatField, videoEncoderField);
            UpdateEncoderOptions(videoFormatField, videoEncoderField, _VideoEncoders);

            // Create audio encoder field
            audioFormatField = SpawnForm<FormEntryDropdown, object>("Audio Encoding", () => audioFormatField.CurrentValue, v => {
                UpdateEncoderOptions(audioFormatField, audioEncoderField, _AudioEncoders);
            });
            audioEncoderField = SpawnForm<FormEntryDropdown, object>("", () => Prefs.AudioEncoder, v => {
                if (Prefs.AudioEncoder == (string)v) return;
                PrefsDirty = true;
                Prefs.AudioEncoder = (string)v;
            });
            audioEncoderField.CurrentValue = Prefs.AudioEncoder; // Initialize valud for encoder update method;
            MakeCompoundField(audioFormatField, audioEncoderField);
            UpdateEncoderOptions(audioFormatField, audioEncoderField, _AudioEncoders);



            SpawnForm<FormEntryHeader>("Quality");
            var resField = SpawnForm<FormEntryVector2, Vector2>("Resolution (px)", () => Prefs.Resolution, x =>
            {
                Prefs.Resolution = new((int)x.x, (int)x.y); PrefsDirty = true;
                UpdateResolutionVisualizer();
            });
            var resActions = SpawnForm<FormEntryButton>("Resolution Presets");
            // --
            resActions.TitleLabel.text = "Asp. Ratio Presets";
            var ratioBtn = Instantiate(resActions.Button, resActions.transform);
            ratioBtn.onClick.AddListener(() =>
            {
                void setRatio(float ratio)
                {
                    resField.FieldX.text = (Prefs.Resolution.y * ratio).ToString("0");
                }

                ContextMenuListAction getItem(string name, float ratio)
                    => new(name + " (" + ratio.ToString("0.####") + ")", () => setRatio(ratio), _checked: Math.Abs(ratio - Prefs.Resolution.x / (float)Prefs.Resolution.y) < 0.001f);

                ContextMenuHolder.main.OpenRoot(new ContextMenuList(
                    new ContextMenuListAction("Standard", () => { }, _enabled: false),
                    getItem("5:4", 5 / 4f),
                    getItem("4:3", 4 / 3f),
                    getItem("3:2", 3 / 2f),

                    new ContextMenuListSeparator(),

                    new ContextMenuListAction("Wide", () => { }, _enabled: false),
                    getItem("16:10", 16 / 10f),
                    getItem("16:9", 16 / 9f),

                    new ContextMenuListSeparator(),

                    new ContextMenuListAction("Ultra-wide", () => { }, _enabled: false),
                    getItem("256:135", 256 / 135f),
                    getItem("21:9", 21 / 9f),
                    getItem("64:27", 64 / 27f),
                    getItem("12:5", 12 / 5f),
                    getItem("32:9", 32 / 9f)
                ), (RectTransform)ratioBtn.transform);
            });
            // --
            resActions.TitleLabel.text = "Resolution Presets";
            resActions.Button.onClick.AddListener(() =>
            {
                void setRes(float res)
                {
                    float ratio = Prefs.Resolution.x / (float)Prefs.Resolution.y;
                    resField.FieldX.text = (res * ratio).ToString("0");
                    resField.FieldY.text = (res).ToString("0");
                }
                ContextMenuListAction getItem(string name, float res)
                    => new(name, () => setRes(res), _checked: Prefs.Resolution.y == res);

                ContextMenuHolder.main.OpenRoot(new ContextMenuList(
                    getItem("480p (SD)", 480),
                    getItem("720p (HD)", 720),
                    getItem("1080p (FHD)", 1080),
                    getItem("1440p (QHD)", 1440),
                    getItem("2160p (4K UHD)", 2160),
                    getItem("2880p (5K)", 2880),
                    getItem("4320p (8K UHD)", 4320)
                ), (RectTransform)resActions.Button.transform);
            });

            var fpsField = SpawnForm<FormEntryFloat, float>("Frame Rate (fps)", () => Prefs.FrameRate, x =>
            {
                Prefs.FrameRate = x; PrefsDirty = true;
            });
            var fpsPresets = SpawnForm<FormEntryButton>("Frame Rate Presets");
            fpsPresets.Button.onClick.AddListener(() =>
            {
                void setFPS(float fps)
                {
                    fpsField.Field.text = fps.ToString();
                }
                ContextMenuListAction getItem(string name, float fps)
                    => new(name, () => setFPS(fps), _checked: Prefs.FrameRate == fps);

                ContextMenuHolder.main.OpenRoot(new ContextMenuList(
                    getItem("24fps (Film)", 24),
                    getItem("25fps (PAL)", 25),
                    getItem("29.97fps (NTSC)", 29.97f),
                    getItem("30fps (Standard SD)", 30),
                    getItem("48fps (Film HD)", 48),
                    getItem("50fps (PAL HD)", 50),
                    getItem("59.94fps (NTSC HD)", 59.94f),
                    getItem("60fps (Standard HD)", 60)
                ), (RectTransform)fpsPresets.Button.transform);
            });
            SpawnForm<FormEntrySpace>();

            var antiAliasingField = SpawnForm<FormEntryDropdown, object>("Anti-Aliasing", () => Prefs.AntiAliasing, a =>
            {
                Prefs.AntiAliasing = (int)a;
            });
            antiAliasingField.ValidValues.Add(0, "None");
            antiAliasingField.ValidValues.Add(2, "2x MSAA");
            antiAliasingField.ValidValues.Add(4, "4x MSAA");
            antiAliasingField.ValidValues.Add(8, "8x MSAA");
            antiAliasingField.ValidValues.Add(16, "16x MSAA");


            SpawnForm<FormEntrySpace>();


            speedField = SpawnForm<FormEntryDropdown, object>("Quality Preset", () => (EncoderSpeed)Prefs.EncoderSpeed, v =>
            {
                Prefs.EncoderSpeed = (int)(EncoderSpeed)v; PrefsDirty = true;
            });
            speedField.TargetEnum(typeof(EncoderSpeed));
            speedField.gameObject.SetActive(Array.Find(_VideoEncoders, x => x.FfmpegArg == Prefs.VideoEncoder).PresetArg != null);


            Vector2 crfRange;

            var videoOptions = SpawnForm<FormEntryDropdown, object>("Video Quality", () => Prefs.VideoQualityMode, o =>
            {
                Prefs.VideoQualityMode = (VideoQualityMode)o;

                crfRange = GetCRFRange(Array.Find(_VideoEncoders, x => x.FfmpegArg == Prefs.VideoEncoder).Format);
                if (Prefs.VideoQualityMode == VideoQualityMode.AdaptiveBitrateCRF)
                {
                    crfField!.SetValue(Mathf.RoundToInt(Mathf.Round(Mathf.LerpUnclamped(crfRange.x, crfRange.y, Prefs.VideoQuality))));
                    crfField.Reset();
                }
                else
                {
                    vqualField!.SetValue(Mathf.RoundToInt(Mathf.InverseLerp(crfRange.x, crfRange.y, Prefs.VideoCrf) * 100));
                    vqualField.Reset();
                }

                f_updateVideoQualityMode();
            });
            void f_updateVideoQualityMode()
            {
                crfField!.gameObject.SetActive(Prefs.VideoQualityMode == VideoQualityMode.AdaptiveBitrateCRF);
                vqualField!.gameObject.SetActive(Prefs.VideoQualityMode == VideoQualityMode.AdaptiveBitrate);
                vbitrateField!.gameObject.SetActive(Prefs.VideoQualityMode == VideoQualityMode.FixedBitrate);
            }

            videoOptions.ValidValues.Add(VideoQualityMode.Auto,               "Automatic");
            videoOptions.ValidValues.Add(VideoQualityMode.FixedBitrate,       "Fixed Bitrate");
            videoOptions.ValidValues.Add(VideoQualityMode.AdaptiveBitrate,    "Adaptive Bitrate");
            videoOptions.ValidValues.Add(VideoQualityMode.AdaptiveBitrateCRF, "Adaptive Bitrate (CRF)");

            crfField = SpawnForm<FormEntryRange, float>("", () => Prefs.VideoCrf, v =>
            {
                Prefs.VideoCrf = Mathf.RoundToInt(v); PrefsDirty = true;
            });
            Vector2 initialCrfRange = GetCRFRange(Array.Find(_VideoEncoders, x => x.FfmpegArg == Prefs.VideoEncoder).Format);
            crfField.Range.minValue = Mathf.Min(initialCrfRange.x, initialCrfRange.y);
            crfField.Range.maxValue = Mathf.Max(initialCrfRange.x, initialCrfRange.y);
            crfField.Range.wholeNumbers = true;

            vqualField = SpawnForm<FormEntryRange, float>("", () => Prefs.VideoQuality * 100, x =>
            {
                Prefs.VideoQuality = x / 100; PrefsDirty = true;
            });
            vqualField.Range.maxValue = 100; vqualField.Range.wholeNumbers = true;

            vbitrateField = SpawnForm<FormEntryFloat, float>("", () => Prefs.VideoBitRate, v =>
            {
                Prefs.VideoBitRate = v;
            });
            f_updateVideoQualityMode();
            
            var audioOptions = SpawnForm<FormEntryDropdown, object>("Audio Quality", () => Prefs.AudioQualityMode, o =>
            {
                Prefs.AudioQualityMode = (AudioQualityMode)o;

                f_updateAudioQualityMode();
            });
            audioOptions.ValidValues.Add(AudioQualityMode.Auto,               "Automatic");
            audioOptions.ValidValues.Add(AudioQualityMode.FixedBitrate,       "Fixed Bitrate");
            void f_updateAudioQualityMode()
            {
                abitrateField!.gameObject.SetActive(Prefs.AudioQualityMode == AudioQualityMode.FixedBitrate);
            }
            abitrateField = SpawnForm<FormEntryInt, int>("", () => Prefs.AudioBitRate, x =>
            {
                Prefs.AudioBitRate = x; PrefsDirty = true;
            });
            f_updateAudioQualityMode();
            


            SpawnForm<FormEntryHeader>("Audio");


            SpawnForm<FormEntryBool, bool>("Include Hit SFX", () => Prefs.AddHitSfx, x =>
            {
                Prefs.AddHitSfx = x; PrefsDirty = true;
            });
            var hitSfxVolField = SpawnForm<FormEntryRange, float>("Hit SFX Volume", () => Prefs.HitSfxVolume, x =>
            {
                Prefs.HitSfxVolume = x; PrefsDirty = true;
            });
            hitSfxVolField.Range.maxValue = 200; hitSfxVolField.Range.wholeNumbers = true;


            SpawnForm<FormEntryHeader>("Other");
            SpawnForm<FormEntryBool, bool>("Open File on Complete", () => Prefs.OpenOnComplete, x =>
            {
                Prefs.OpenOnComplete = x; PrefsDirty = true;
            });

            LayoutRebuilder.ForceRebuildLayoutImmediate((RectTransform)transform);
            UpdateResolutionVisualizer();
        }

        public void DownloadFFmpeg() 
        {
            Application.OpenURL(FFmpegDownloadLink);
        }

        public void CheckFFmpeg()
        {
            if (!IsAnimating) 
                StartCoroutine(CheckFFmpegRoutine());
        }

        public IEnumerator CheckFFmpegRoutine()
        {
            IsAnimating = true;
            string output = "";
            FFmpegDisclaimer.SetActive(false);
            BusyDisclaimer.SetActive(true);
            BusyLabel.text = "Checking FFmpeg...";
            Task task = Task.Run(async () => {
                output = (await ffmpeg("-version")).Output;
                UnityEngine.Debug.Log(output);
                Match m = Regex.Match(output, @"^ffmpeg version ([^\s]+)");
                if (!m.Success) throw new Exception("Executable doesn't seem to be FFmpeg");
                FFmpegVersion = m.Groups[1].Value;
            });
            yield return new WaitUntil(() => task.IsCompleted);
            if (task.Exception != null) 
            {
                BusyLabel.text = "There was an error checking FFmpeg:\n" + task.Exception.Message;
                yield break;
            }
            BusyDisclaimer.SetActive(false);
            IsAnimating = false;
        }

        public void Render() 
        {
            transform.Translate(2 * Screen.height * Vector2.down);
            
            _ = RenderRoutine();
        }

        // Hit SFX overlay
        //
        // The hit sound clips (Normal/Catch/Flick) live under a Resources folder, so in
        // a player build they are packed into the engine's asset archive and no longer
        // exist as files on disk. Loading them as AudioClips and pulling the samples out
        // resolves them the same way chart playback does, in-editor and in a build alike.
        // Must be called from the main thread -- Resources.Load is not thread-safe.
        private static PcmAudio LoadHitSfx(string clipName)
        {
            var clip = Resources.Load<AudioClip>("Sounds/" + clipName);
            if (clip == null) throw new Exception($"Hit SFX clip not found in Resources: Sounds/{clipName}");

            // Clips imported without Preload Audio Data start unloaded, and GetData would
            // hand back silence for them. These assets have Load In Background off, so the
            // load is synchronous and the data is ready when LoadAudioData returns.
            if (clip.loadState != AudioDataLoadState.Loaded && !clip.LoadAudioData())
                throw new Exception($"Failed to load audio data for hit SFX clip: Sounds/{clipName}");

            float[] floatSamples = new float[clip.samples * clip.channels];
            if (!clip.GetData(floatSamples, 0))
                throw new Exception($"Failed to read samples from hit SFX clip: Sounds/{clipName}");

            short[] samples = new short[floatSamples.Length];
            for (int i = 0; i < samples.Length; i++)
                samples[i] = (short)Math.Clamp((int)Math.Round(floatSamples[i] * short.MaxValue), short.MinValue, short.MaxValue);

            return new PcmAudio { Samples = samples, Channels = clip.channels, SampleRate = clip.frequency };
        }

        private struct HitSfxEvent
        {
            public float Time; // seconds, relative to the render's output timeline (timeRange.x)
            public HitObject.HitType Type;
            public bool Flickable;
        }

        // Minimal 16-bit PCM WAV reader/writer for the hit-sfx mixing pass below.
        // Both files involved are ffmpeg's own -c:a pcm_s16le output, so a full RIFF
        // parser isn't needed -- just enough chunk-walking to find "fmt " and "data".
        private struct PcmAudio
        {
            public short[] Samples; // interleaved
            public int Channels;
            public int SampleRate;
        }

        private static PcmAudio ReadWavPcm16(string path)
        {
            using var stream = File.OpenRead(path);
            using var reader = new BinaryReader(stream);

            reader.ReadBytes(4); // "RIFF"
            reader.ReadInt32();  // file size
            reader.ReadBytes(4); // "WAVE"

            int channels = 0, sampleRate = 0, bitsPerSample = 0;
            short[] samples = null;

            while (stream.Position + 8 <= stream.Length)
            {
                string chunkId = Encoding.ASCII.GetString(reader.ReadBytes(4));
                int chunkSize = reader.ReadInt32();
                long chunkEnd = stream.Position + chunkSize;

                if (chunkId == "fmt ")
                {
                    reader.ReadInt16(); // audio format
                    channels = reader.ReadInt16();
                    sampleRate = reader.ReadInt32();
                    reader.ReadInt32(); // byte rate
                    reader.ReadInt16(); // block align
                    bitsPerSample = reader.ReadInt16();
                }
                else if (chunkId == "data")
                {
                    if (bitsPerSample != 16) throw new Exception($"Expected 16-bit PCM WAV, got {bitsPerSample}-bit: {path}");
                    samples = new short[chunkSize / 2];
                    for (int i = 0; i < samples.Length; i++) samples[i] = reader.ReadInt16();
                }

                stream.Position = chunkEnd + (chunkEnd % 2); // chunks are word-aligned
            }

            if (samples == null) throw new Exception("WAV file has no data chunk: " + path);
            return new PcmAudio { Samples = samples, Channels = channels, SampleRate = sampleRate };
        }

        private static void WriteWavPcm16(string path, PcmAudio audio)
        {
            using var stream = File.Create(path);
            using var writer = new BinaryWriter(stream);

            int byteRate = audio.SampleRate * audio.Channels * 2;
            int blockAlign = audio.Channels * 2;
            int dataSize = audio.Samples.Length * 2;

            writer.Write(Encoding.ASCII.GetBytes("RIFF"));
            writer.Write(36 + dataSize);
            writer.Write(Encoding.ASCII.GetBytes("WAVE"));
            writer.Write(Encoding.ASCII.GetBytes("fmt "));
            writer.Write(16);
            writer.Write((short)1); // PCM
            writer.Write((short)audio.Channels);
            writer.Write(audio.SampleRate);
            writer.Write(byteRate);
            writer.Write((short)blockAlign);
            writer.Write((short)16);
            writer.Write(Encoding.ASCII.GetBytes("data"));
            writer.Write(dataSize);
            foreach (short s in audio.Samples) writer.Write(s);
        }

        // Linear-interpolation resample, used only for sfx clips whose native sample
        // rate doesn't match the mix's target rate (Flick.wav is 48kHz, the others are
        // 44.1kHz). Cheap, and only ever run once per distinct clip -- not per hit.
        private static PcmAudio ResampleIfNeeded(PcmAudio audio, int targetRate)
        {
            if (audio.SampleRate == targetRate) return audio;

            int channels = audio.Channels;
            int srcFrames = audio.Samples.Length / channels;
            int dstFrames = (int)Math.Round(srcFrames * (double)targetRate / audio.SampleRate);
            short[] outSamples = new short[dstFrames * channels];

            for (int i = 0; i < dstFrames; i++)
            {
                double srcPos = i * (double)audio.SampleRate / targetRate;
                int i0 = Math.Min((int)srcPos, srcFrames - 1);
                int i1 = Math.Min(i0 + 1, srcFrames - 1);
                double frac = srcPos - i0;
                for (int c = 0; c < channels; c++)
                {
                    short s0 = audio.Samples[i0 * channels + c];
                    short s1 = audio.Samples[i1 * channels + c];
                    outSamples[i * channels + c] = (short)(s0 + (s1 - s0) * frac);
                }
            }

            return new PcmAudio { Samples = outSamples, Channels = channels, SampleRate = targetRate };
        }

        // Additively mixes sfxAudio into destination at timeSeconds, scaled by volume,
        // clamping to avoid int16 overflow. destination must already match sfxAudio's
        // sample rate/channel count (resample beforehand via ResampleIfNeeded).
        private static void MixInPlace(PcmAudio destination, PcmAudio sfxAudio, float timeSeconds, float volume)
        {
            int channels = destination.Channels;
            int destStartFrame = (int)Math.Round(timeSeconds * destination.SampleRate);
            int sfxFrames = sfxAudio.Samples.Length / channels;
            int destFrames = destination.Samples.Length / channels;

            for (int frame = 0; frame < sfxFrames; frame++)
            {
                int destFrame = destStartFrame + frame;
                if (destFrame < 0) continue;
                if (destFrame >= destFrames) break;

                for (int c = 0; c < channels; c++)
                {
                    int destIdx = destFrame * channels + c;
                    int mixed = destination.Samples[destIdx] + (int)Math.Round(sfxAudio.Samples[frame * channels + c] * volume);
                    destination.Samples[destIdx] = (short)Math.Clamp(mixed, short.MinValue, short.MaxValue);
                }
            }
        }

        private string _EtaString;

        private Queue<(float time, float msPerFrame)> _RecentFrameTimes;
        async Task BeginRenderOverlay(Behaviors.Chartmaker.Chartmaker chartmaker)
        {
            // Snapshot the whole editor (canvas included).
            Texture2D colorShot = ScreenCapture.CaptureScreenshotAsTexture();

            // The screenshot is filled at the end of the frame the capture was requested.
            await Task.Yield();

            int width = colorShot.width;
            int height = colorShot.height;

            Texture2D monoShot = new Texture2D(width, height, TextureFormat.RGB24, false);

            Color32[] pixels = colorShot.GetPixels32();
            for (int i = 0; i < pixels.Length; i++)
            {
                byte luma = (byte)(0.299f * pixels[i].r + 0.587f * pixels[i].g + 0.114f * pixels[i].b);
                pixels[i] = new Color32(luma, luma, luma, 255);
            }
            BoxBlur(pixels, width, height, 8);
            monoShot.SetPixels32(pixels);
            monoShot.Apply();

            chartmaker.RenderOverlayColor.texture = colorShot;
            chartmaker.RenderOverlayMono.texture = monoShot;
            chartmaker.RenderOverlayMono.color = new Color(1, 1, 1, 0);
            chartmaker.RenderOverlayCanvas.gameObject.SetActive(true);

            float interfaceScale = chartmaker.ChartmakerCanvas.scaleFactor;
            CanvasScaler overlayScaler = chartmaker.RenderOverlayCanvas.GetComponent<CanvasScaler>();
            if (overlayScaler) overlayScaler.scaleFactor = interfaceScale;
            chartmaker.RenderOverlayCanvas.scaleFactor = interfaceScale;

            _LoaderParent = chartmaker.Loader.transform.parent;
            _LoaderSibling = chartmaker.Loader.transform.GetSiblingIndex();
            chartmaker.Loader.transform.SetParent(chartmaker.RenderOverlayCanvas.transform, false);

            // Fade the desaturated (blurred) layer in over the colour one.
            await Ease.Animate(0.5f, t =>
            {
                float eased = Ease.Get(t, EaseFunction.Cubic, EaseMode.Out);
                if (chartmaker.RenderOverlayMono)
                    chartmaker.RenderOverlayMono.color = new Color(1, 1, 1, eased);
            }, System.Threading.CancellationToken.None);
        }

        static void BoxBlur(Color32[] pixels, int width, int height, int radius)
        {
            if (radius < 1 || width < 1 || height < 1)
                return;

            Color32[] temp = new Color32[pixels.Length];

            for (int y = 0; y < height; y++)
            {
                int row = y * width;
                int r = 0, g = 0, b = 0, count = 0;

                for (int x = -radius; x <= radius; x++)
                {
                    Color32 c = pixels[row + Mathf.Clamp(x, 0, width - 1)];
                    r += c.r; g += c.g; b += c.b; count++;
                }

                for (int x = 0; x < width; x++)
                {
                    temp[row + x] = new Color32((byte)(r / count), (byte)(g / count), (byte)(b / count), 255);
                    Color32 add = pixels[row + Mathf.Clamp(x + radius + 1, 0, width - 1)];
                    Color32 sub = pixels[row + Mathf.Clamp(x - radius, 0, width - 1)];
                    r += add.r - sub.r; g += add.g - sub.g; b += add.b - sub.b;
                }
            }

            for (int x = 0; x < width; x++)
            {
                int r = 0, g = 0, b = 0, count = 0;

                for (int y = -radius; y <= radius; y++)
                {
                    Color32 c = temp[Mathf.Clamp(y, 0, height - 1) * width + x];
                    r += c.r; g += c.g; b += c.b; count++;
                }

                for (int y = 0; y < height; y++)
                {
                    pixels[y * width + x] = new Color32((byte)(r / count), (byte)(g / count), (byte)(b / count), 255);
                    Color32 add = temp[Mathf.Clamp(y + radius + 1, 0, height - 1) * width + x];
                    Color32 sub = temp[Mathf.Clamp(y - radius, 0, height - 1) * width + x];
                    r += add.r - sub.r; g += add.g - sub.g; b += add.b - sub.b;
                }
            }
        }

        void EndRenderOverlay(Behaviors.Chartmaker.Chartmaker chartmaker)
        {
            if (chartmaker.Loader && _LoaderParent)
            {
                chartmaker.Loader.transform.SetParent(_LoaderParent, false);
                chartmaker.Loader.transform.SetSiblingIndex(_LoaderSibling);
            }

            if (chartmaker.RenderOverlayCanvas)
                chartmaker.RenderOverlayCanvas.gameObject.SetActive(false);
        }

        public async Task RenderRoutine()
        {
            IsAnimating = true;

            // FFmpeg process setup
            Stream ffmpegInputStream = null;
            Task ffmpegTask = null;
            string songPcmPath = null;
            string mixedAudioPath = null;

            Texture2D tex = null;
            RenderTexture rtex = null;
            RenderTexture rtexAlt = null;

            // The slot buffers are native memory, so they are released by hand in the
            // cleanup below rather than left to the garbage collector.
            var allSlots = new List<CaptureSlot>();

            // The thread that copies the frames out and writes them to the pipe. It is
            // held here so the cleanup below can wait for it on the paths that do not
            // go through the normal end of the render.
            Thread readerThread = null;

            var chartmaker = Behaviors.Chartmaker.Chartmaker.main;
            var loaderPanel = chartmaker.LoaderPanel;

            chartmaker.RenderInProgress = true;

            // The render drives the scene from its own clock and takes its audio from
            // ffmpeg reading the song file directly, so the editor's audio source has
            // nothing to do while it runs. Put the playhead back where it was when the
            // render ends (completed or cancelled), so the editor isn't left at the
            // render's last frame.
            float restorePlayhead = chartmaker.SongTime;

            // A playing source would sound the song over the render, and it would also
            // set the editor's per-frame hit sounds off. Parking the playhead also
            // stops the pre-song lead-in, which would otherwise start the source
            // part-way through the render. It is restored at the end of the render.
            bool songWasPlaying = chartmaker.IsPlaying;
            if (songWasPlaying)
            {
                chartmaker.SeekTo(0);
                if (chartmaker.SongSource) chartmaker.SongSource.Pause();
            }

            bool chartmakerCanvasWasEnabled = chartmaker.ChartmakerCanvas.enabled;

            bool cancelFlag = false;

            // Every progress update in the capture loop costs a full Unity frame, since
            // an awaited continuation resumes on the next player loop pass -- and with
            // vsync that frame blocks on vblank for ~16.7ms of idle time. The loader
            // covers the editor for the duration, so there is nothing on screen worth
            // tearing protection; dropping vsync makes those yields cheap enough to
            // afford. Captured on the way in rather than read from prefs so whatever the
            // user actually had set is what gets restored.
            int previousVSyncCount = QualitySettings.vSyncCount;
            QualitySettings.vSyncCount = 0;

            try
            {
                InitializeETATracking();

                chartmaker.Loader.SetActive(true);
                loaderPanel.ActionLabel.text = "Rendering...";
                loaderPanel.ProgressBar.value = 0;
                loaderPanel.ProgressLabel.text = "Initializing...";
                loaderPanel.SetCancelButton(() => cancelFlag = true);

                await Task.Delay(300);

                await BeginRenderOverlay(chartmaker);
                chartmaker.ChartmakerCanvas.enabled = false;

                // Pre-calculate constants
                var resolution = Prefs.Resolution;
                var frameRate = Prefs.FrameRate;
                var timeRange = TimeRange;

                // Most video encoders (including libx264) require even width/height
                // since yuv420p subsamples chroma by half in each dimension -- an odd
                // value makes libx264 fail to open the encoder at all, which otherwise
                // just surfaces as the generic "process ended prematurely" error.
                // Don't bail out on this, just silently fix the resolution instead
                if (resolution.x % 2 != 0 || resolution.y % 2 != 0)
                {
                    resolution.x = resolution.x / 2 * 2;
                    resolution.y = resolution.y / 2 * 2;
                }

                float delta = 1f / frameRate;
                int totalFrames = Mathf.CeilToInt((float)((timeRange.y - timeRange.x) * (double)frameRate));
                float camHeight = Mathf.Min(1f, 7f / 4f * resolution.x / resolution.y) * 0.9f;
                float fov = Mathf.Atan2(Mathf.Tan(30f * Mathf.Deg2Rad), camHeight) * 2f * Mathf.Rad2Deg;

                RenderFormatItem currentEncoder = Array.Find(_VideoEncoders, x => x.FfmpegArg == Prefs.VideoEncoder);

                Vector2 crfRange = GetCRFRange(currentEncoder.Format);
                string videoQualityOptions = Prefs.VideoQualityMode switch {
                    VideoQualityMode.FixedBitrate => $"-b:v {Prefs.VideoBitRate}k",
                    VideoQualityMode.AdaptiveBitrate => $"-crf {Mathf.RoundToInt(Mathf.LerpUnclamped(crfRange.x, crfRange.y, Prefs.VideoQuality))}",
                    VideoQualityMode.AdaptiveBitrateCRF => $"-crf {Prefs.VideoCrf}",
                    _ => "",
                };
                string audioQualityOptions = Prefs.AudioQualityMode switch
                {
                    AudioQualityMode.FixedBitrate => $"-b:a {Prefs.AudioBitRate}k",
                    _ => "",
                };

                string presetOption = currentEncoder.PresetArg != null
                    ? $"{currentEncoder.PresetArg} {currentEncoder.Presets[(EncoderSpeed)Prefs.EncoderSpeed]} "
                    : "";

                string videoFormatArg = Prefs.VideoEncoder;
                string audioFormatArg = Prefs.AudioEncoder;
                string extensionArg = ((MediaFormat)Prefs.OutputType).ToString();

                // Setup camera and render texture
                //
                // Two targets are used and alternated between frames. A readback of
                // one of them stays in flight while the next frame is rendered into
                // the other, so the GPU is never left idle waiting for the CPU to
                // copy the previous frame out. Reading a target and rendering into
                // it at the same time is what the alternation avoids.
                int originalAntiAliasing;
                try
                {
                    originalAntiAliasing = QualitySettings.antiAliasing;
                    QualitySettings.antiAliasing = Prefs.AntiAliasing;

                    rtex    = new RenderTexture(resolution.x, resolution.y, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
                    rtexAlt = new RenderTexture(resolution.x, resolution.y, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);

                    _Camera.targetTexture = rtex;
                    _Camera.rect = new Rect(0, 0, resolution.x, resolution.y);
                    _Camera.fieldOfView = fov;

                    rtex.Create();
                    rtexAlt.Create();
                }
                catch (Exception e)
                {
                    throw new Exception("Failed to create render texture: " + e.Message);
                }

                // Use RGB24 format for direct byte access - no alpha channel needed
                tex = new Texture2D(resolution.x, resolution.y, TextureFormat.RGBA32, false);
                Rect rectConfig = new(0, 0, resolution.x, resolution.y);

                // Setup output path
                string folder = Helper.GetRenderFolder();

                Directory.CreateDirectory(folder);

                string outputPath = Path.Combine(
                    folder,
                    (string.IsNullOrWhiteSpace(OutputPath) ? DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString() : OutputPath) + "." + extensionArg);

                // Cache commonly used objects
                var songSource = chartmaker.SongSource;
                var informationBar = InformationBar.main;
                var playerView = PlayerView.main;

                // Setup FFmpeg arguments for streaming input
                string audioPath = Path.Combine(Path.GetDirectoryName(chartmaker.CurrentSongPath)!, chartmaker.CurrentSong.ClipPath);

                float leadIn = timeRange.x < 0 ? -timeRange.x : 0f;
                float audioStart = leadIn > 0 ? 0f : timeRange.x;
                float renderDuration = totalFrames / frameRate;
                var invariant = System.Globalization.CultureInfo.InvariantCulture;

                // If hit SFX are enabled, pre-mix the song + hit sounds into a single
                // plain WAV *before* video capture starts, so the video-encode pass
                // below ends up with one already-correct audio file and no per-hit
                // work of its own. Mixing the hit overlay inside the same ffmpeg
                // process that's encoding the live video pipe both desyncs the sfx
                // timing and competes with Unity's render/readback loop for CPU on
                // dense charts, stuttering the captured video.
                //
                // The hits themselves are summed straight into the decoded PCM here in
                // C# rather than via ffmpeg's asplit/adelay/amix filters: that filter
                // graph needs one node per hit occurrence and its cost scales with the
                // chart's hit count, whereas direct summing only costs
                // O(hits * clip length) regardless of how long the render is.
                if (Prefs.AddHitSfx && Prefs.HitSfxVolume > 0 && chartmaker.CurrentChart != null)
                {
                    var timing = chartmaker.CurrentSong.Timing;
                    List<HitSfxEvent> hitSfxEvents = new();
                    foreach (var lane in chartmaker.CurrentChart.Lanes)
                    {
                        foreach (var hit in lane.Objects)
                        {
                            if (hit.IsFake) continue;

                            float outputTime = timing.ToSeconds(hit.Offset) - timeRange.x;
                            if (outputTime < 0 || outputTime > renderDuration) continue;
                            hitSfxEvents.Add(new HitSfxEvent { Time = outputTime, Type = hit.Type, Flickable = hit.Flickable });
                        }
                    }

                    if (hitSfxEvents.Count > 0)
                    {
                        const int mixSampleRate = 44100;
                        const int mixChannels = 2;

                        loaderPanel.ProgressLabel.text = "Decoding song audio...";

                        int leadInMs = (int)Math.Round(leadIn * 1000);
                        string leadInFilter = leadIn > 0 ? $"-af \"adelay={leadInMs}|{leadInMs}\" " : "";
                        songPcmPath = Path.Combine(folder, "songpcm_" + Guid.NewGuid().ToString("N") + ".wav");
                        string decodeArgs = $"-ss {audioStart.ToString(invariant)} -t {(timeRange.y - audioStart).ToString(invariant)} -i \"{audioPath}\" " +
                                            leadInFilter +
                                            $"-ar {mixSampleRate} -ac {mixChannels} -c:a pcm_s16le -t {renderDuration.ToString(invariant)} " +
                                            $"-y \"{songPcmPath}\"";

                        // Track progress by parsing ffmpeg's own "time=HH:MM:SS.ss"
                        // progress lines. The callback fires on ffmpeg's stderr-reading
                        // background thread so it only ever writes a plain float; the
                        // polling loop below runs on the main thread, like the rest of
                        // this routine, and is what's allowed to touch loaderPanel.
                        float decodeElapsed = 0f;
                        var timeRegex = new Regex(@"time=(\d+):(\d+):(\d+(?:\.\d+)?)");
                        Task<ProcessOutput> decodeTask = ffmpeg(decodeArgs, line =>
                        {
                            Match m = timeRegex.Match(line);
                            if (m.Success)
                            {
                                decodeElapsed = float.Parse(m.Groups[1].Value, invariant) * 3600
                                              + float.Parse(m.Groups[2].Value, invariant) * 60
                                              + float.Parse(m.Groups[3].Value, invariant);
                            }
                        });

                        while (!decodeTask.IsCompleted)
                        {
                            loaderPanel.ProgressBar.value = renderDuration > 0 ? Mathf.Clamp01(decodeElapsed / renderDuration) : 0f;
                            loaderPanel.ProgressLabel.text = $"Decoding song audio... ({decodeElapsed:0.0}s / {renderDuration:0.0}s)";
                            await Task.Yield();
                        }
                        var decodeResult = await decodeTask;

                        if (decodeResult.ExitCode != 0 || !File.Exists(songPcmPath))
                            throw new Exception("Failed to decode song audio for hit SFX mixing:\n" + decodeResult.Output);

                        loaderPanel.ProgressBar.value = 0;
                        loaderPanel.ProgressLabel.text = $"Applying hit SFX... ({hitSfxEvents.Count} hits)";
                        await Task.Yield();

                        PcmAudio mixBuffer = ReadWavPcm16(songPcmPath);
                        if (mixBuffer.Channels != mixChannels)
                            throw new Exception($"Expected {mixChannels}-channel decoded song audio, got {mixBuffer.Channels}");

                        var sfxCache = new Dictionary<string, PcmAudio>();
                        PcmAudio GetSfx(string clipName)
                        {
                            if (!sfxCache.TryGetValue(clipName, out var audio))
                            {
                                audio = ResampleIfNeeded(LoadHitSfx(clipName), mixSampleRate);
                                // MixInPlace walks the sfx with the destination's channel
                                // count, so a layout mismatch would read past the clip.
                                if (audio.Channels != mixChannels)
                                    throw new Exception($"Expected a {mixChannels}-channel hit SFX clip, got {audio.Channels}: Sounds/{clipName}");
                                sfxCache[clipName] = audio;
                            }
                            return audio;
                        }

                        float hitVolume = Math.Max(0f, Prefs.HitSfxVolume) / 100f;

                        int i = 0;
                        foreach (var hit in hitSfxEvents)
                        {
                            MixInPlace(mixBuffer, GetSfx(hit.Type == HitObject.HitType.Catch ? "Catch Hit" : "Normal Hit"), hit.Time, hitVolume);
                            // Flickable is a modifier on top of the hit type, not a
                            // replacement, so its sfx layers over the base hit sound.
                            if (hit.Flickable) MixInPlace(mixBuffer, GetSfx("Flick"), hit.Time, hitVolume);
                            i++;

                            // TODO this should show the progress to the user
                            // if (i % 10 == 0)
                            // {
                            //     loaderPanel.ProgressBar.value = i / (float)hitSfxEvents.Count;
                            //     loaderPanel.ProgressLabel.text = $"Applying hit SFX... ({i}/{hitSfxEvents.Count})";
                            // }
                        }

                        mixedAudioPath = Path.Combine(folder, "hitsfxmix_" + Guid.NewGuid().ToString("N") + ".wav");
                        WriteWavPcm16(mixedAudioPath, mixBuffer);

                        File.Delete(songPcmPath);
                        songPcmPath = null;

                        loaderPanel.ProgressLabel.text = "Initializing...";
                    }
                }

                // The pre-mixed file is already trimmed and lead-in padded, so it needs
                // no -ss/-t/-itsoffset of its own -- just map it straight in.
                string audioInputArgs = mixedAudioPath != null
                    ? $"-i \"{mixedAudioPath}\" "
                    : (leadIn > 0 ? $"-itsoffset {leadIn.ToString(invariant)} " : "") +
                      $"-ss {audioStart.ToString(invariant)} -t {renderDuration.ToString(invariant)} -i \"{audioPath}\" ";

                string frameRateArg = frameRate.ToString(invariant);

                // The pipe carries the readback's native 4-byte layout rather than
                // packed RGB. Explicitly requesting an RGB8 readback from an ARGB32
                // target is a driver-side format conversion, and both D3D11 and Mesa
                // reject it -- the request comes back with hasError and the render
                // falls back to the slow synchronous path. Native-format readbacks
                // are accepted everywhere, and ffmpeg converts the channels for free
                // on its own threads.
                // The device also dictates the channel order: D3D and Metal store
                // ARGB32 as BGRA in memory, GL and Vulkan as RGBA.
                bool bgraSource =
                    SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Direct3D11 ||
                    SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Direct3D12 ||
                    SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Metal;
                string pipePixFmt = bgraSource ? "bgra" : "rgba";

                string ffmpegArgs = $"-f rawvideo -pix_fmt {pipePixFmt} -s {resolution.x}x{resolution.y} -r {frameRateArg} -i pipe:0 " +
                                    audioInputArgs +
                                    $"-map 0:v -map 1:a " +
                                    // vflip puts the raw bytes the right way up. Unity's readback
                                    // is bottom-up (row 0 is the bottom of the image) and rawvideo
                                    // expects the opposite, so the flip has to happen somewhere.
                                    // Doing it here rather than in the capture loop keeps a
                                    // full-frame copy per frame off the render thread, and it
                                    // runs on ffmpeg's own threads instead.
                                    $"-vcodec {videoFormatArg} -vf vflip,format=rgb24 -pix_fmt yuv420p -acodec {audioFormatArg} " +
                                    presetOption +
                                    $"{videoQualityOptions} {audioQualityOptions} " +
                                    $"-r {frameRateArg} -fps_mode cfr " +
                                    $"-y \"{outputPath}\"";

                UnityEngine.Debug.Log("FFmpeg args: " + ffmpegArgs);

                // Start FFmpeg process
                ProcessStartInfo startInfo = new ProcessStartInfo(Prefs.FFmpegPath)
                {
                    Arguments = ffmpegArgs,
                    UseShellExecute = false,
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };

                FFmpegProcess = new Process { StartInfo = startInfo };
                FFmpegProcess.Start();
                ffmpegInputStream = FFmpegProcess.StandardInput.BaseStream;

                // Start async task to read FFmpeg output (for debugging/logging). The reader is
                // captured locally: KillFFmpegProcess() nulls the process field, so reading it
                // here would only throw once the encode is cancelled.
                StreamReader errorReader = FFmpegProcess.StandardError;

                ffmpegTask = Task.Run(() =>
                {
                    try
                    {
                        string line;
                        while ((line = errorReader.ReadLine()) != null)
                        {
                            UnityEngine.Debug.Log($"FFmpeg: {line}");
                        }
                    }
                    catch (Exception)
                    {
                        // The stream is closed when the encode ends or is cancelled; nothing to read.
                    }
                });

                float frameOrigin = timeRange.x;
                int frameIndex = 0;
                int framePipedIndex = 0;
                int frameYieldIndex = 0;

                // Yield pacing. Handing the main thread back to Unity costs a whole
                // player loop, so progress updates are bought with render time. Rather
                // than guess that price it gets measured: the cost of one yield and the
                // cost of one captured frame, both smoothed, feed YieldInterval() below.
                // This is the only knob -- the share of render time spent on yields.
                const double yieldOverheadBudget = 0.05;
                var captureTimer = System.Diagnostics.Stopwatch.StartNew();
                var yieldTimer = new System.Diagnostics.Stopwatch();
                var poolWaitTimer = new System.Diagnostics.Stopwatch();
                double avgCaptureMs = 0;
                double avgYieldMs = 0;
                double avgPoolWaitMs = 0;
                double lastPacingLogSec = 0;

                var updateSceneTimer = new System.Diagnostics.Stopwatch();
                var renderTimer = new System.Diagnostics.Stopwatch();
                var requestTimer = new System.Diagnostics.Stopwatch();
                double updateSceneMs = 0, renderMs = 0, requestMs = 0;
                int pacingFrameCount = 0;

                loaderPanel.ProgressLabel.text = $"Streaming frames... (0/{totalFrames})";

                ConcurrentQueue<CaptureSlot> readerQueue = new();
                bool rendering = true;
                bool brokenPipe = false;
                Exception pipeError = null;
                string readbackError = null;

                // Frames are recycled through a fixed pool of slots rather than
                // allocated per frame. A slot belongs to exactly one stage at a time:
                // the free list, the render thread filling it, the in flight list, the
                // reader queue, or the reader thread writing it out. The reader thread
                // only hands a slot back once its bytes have reached the pipe, so the
                // pool size doubles as the queue depth -- the producer stalls on an
                // empty free list, and a slot can never be refilled while a queued
                // frame still points at it.
                int frameSize = resolution.x * resolution.y * 4; // native readback layout = 4 bytes per pixel

                // Enough slack to ride out encoder hiccups without pinning gigabytes:
                // 16 slots is about 100 MB at 1080p. Larger resolutions shrink the
                // pool to stay inside the memory budget, down to a floor of two so the
                // readback and the pipe can still overlap.
                long framebufferLimit = 2_000_000_000;
                if (SystemInfo.systemMemorySize > 0) framebufferLimit = Math.Min(
                    framebufferLimit,
                    SystemInfo.systemMemorySize * 1_048_576L / 5 // 20% of system's memory
                );
                int poolSize = (int)Math.Clamp(framebufferLimit / frameSize, 2, 16);

                ConcurrentQueue<CaptureSlot> freeSlots = new();
                for (int i = 0; i < poolSize; i++)
                {
                    var slot = new CaptureSlot();
                    slot.Payload = new NativeArray<byte>(frameSize, Allocator.Persistent, NativeArrayOptions.UninitializedMemory);

                    allSlots.Add(slot);
                    freeSlots.Enqueue(slot);
                }

                // The reader thread owns everything past the readback: it copies the
                // frame out and writes it to the pipe. The render thread never touches
                // the frame's bytes.
                //
                // The GPU's completion flag can only be read from the render thread,
                // so the render thread is the one that notices a frame has landed and
                // hands it over. What it does not do is wait for the GPU: the frames
                // are read back into slots that stay checked out until the reader
                // thread is done with them, so the GPU can be many frames behind
                // before anything here has to wait for it.
                //
                // The copy lands in a single scratch buffer that the reader thread
                // reuses for every frame, so the frames are not buffered twice.
                byte[] readerScratch = new byte[frameSize];

                long readerCopyUs = 0;
                long readerWriteUs = 0;
                long gpuLatencyUs = 0;
                int gpuLatencyCount = 0;

                readerThread = new Thread(() =>
                {
                    while (rendering || !readerQueue.IsEmpty)
                    {
                        if (!readerQueue.TryDequeue(out var slot))
                        {
                            Thread.Sleep(1);
                            continue;
                        }

                        try
                        {
                            var copyTimer = System.Diagnostics.Stopwatch.StartNew();
                            NativeArray<byte>.Copy(slot.Payload, readerScratch, frameSize);
                            copyTimer.Stop();
                            Interlocked.Add(ref readerCopyUs, (long)(copyTimer.Elapsed.TotalMilliseconds * 1000));

                            var writeTimer = System.Diagnostics.Stopwatch.StartNew();
                            ffmpegInputStream.Write(readerScratch, 0, frameSize);
                            ffmpegInputStream.Flush();
                            writeTimer.Stop();
                            Interlocked.Add(ref readerWriteUs, (long)(writeTimer.Elapsed.TotalMilliseconds * 1000));

                            framePipedIndex++;
                        }
                        catch (Exception e)
                        {
                            pipeError = e;
                            brokenPipe = true;
                            rendering = false;
                            break;
                        }
                        finally
                        {
                            // Only safe to recycle once the bytes are in the pipe.
                            freeSlots.Enqueue(slot);
                        }
                    }

                    if (!rendering)
                        ffmpegInputStream.Close();
                });

                readerThread.Start();


                // Async GPU readback hides PCI transfer latency by overlapping the
                // readback of frame N with the scene update and render of frame N+1.
                // Falls back to synchronous ReadPixels on APIs that don't support it
                // (OpenGL ES — Android builds).
                bool useAsyncReadback = SystemInfo.supportsAsyncGPUReadback;

                {
                    // One-shot diagnostics for the async readback path. The readback
                    // works in the editor but has failed in every player so far, and
                    // guessing at the cause has not narrowed it down -- these two
                    // probes bracket it instead: a minimal 4x4 target and one that
                    // matches the real render targets exactly. If even the tiny one
                    // errors, the player rejects readbacks wholesale; if only the
                    // big one does, it is something about the target's setup.
                    void ReadbackProbe(string label, int w, int h, int depth)
                    {
                        RenderTexture probe = new(w, h, depth, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
                        probe.Create();
                        RenderTexture.active = probe;
                        GL.Clear(false, true, new Color(0.25f, 0.5f, 0.75f));
                        AsyncGPUReadbackRequest req = AsyncGPUReadback.Request(probe, 0);
                        req.WaitForCompletion();
                        UnityEngine.Debug.Log($"[AsyncReadbackProbe] {label}: hasError={req.hasError} size={req.width}x{req.height} layers={req.layerCount} device={SystemInfo.graphicsDeviceType} supported={SystemInfo.supportsAsyncGPUReadback}");
                        RenderTexture.active = null;
                        probe.Release();
                        Destroy(probe);
                    }

                    if (useAsyncReadback)
                    {
                        ReadbackProbe("4x4 no depth", 4, 4, 0);
                        ReadbackProbe("4x4 depth 24", 4, 4, 24);
                        ReadbackProbe("full-size no depth", resolution.x, resolution.y, 0);
                        ReadbackProbe("full-size with depth", resolution.x, resolution.y, 24);
                    }
                }

                // Shared helpers used by both paths.
                //
                // Writing to a TMP label rebuilds its mesh, and the capture loop can
                // reach this thousands of times over a render -- the encoder-wait loop
                // alone calls it once per player loop pass. Ten times a second is
                // enough for the bar to look alive and cheap enough to be free.
                double lastProgressUpdate = -1;
                void UpdateProgress()
                {
                    double now = renderStopwatch.Elapsed.TotalSeconds;
                    if (lastProgressUpdate >= 0 && now - lastProgressUpdate < 0.1) return;
                    lastProgressUpdate = now;

                    UpdateETAProgress(framePipedIndex, totalFrames);
                    loaderPanel.ActionLabel.text = $"Rendering... ({framePipedIndex} / {totalFrames})";
                    loaderPanel.ProgressLabel.text = _EtaString;
                    loaderPanel.ProgressBar.value = (float)framePipedIndex / totalFrames;
                }

                static double Smooth(double average, double sample)
                    => average <= 0 ? sample : average + 0.2 * (sample - average);

                // Captured frames to run between progress updates, from the measured
                // cost of a yield (C) and of a captured frame (W). Holding yields to a
                // share p of total time means p = C / (N*W + C), so N = (C/W)(1-p)/p.
                //
                // Substituting back, the interval between updates comes out at C/p with
                // W cancelling: how responsive the UI can be depends on what a player
                // loop costs, not on how fast the render is. Tightening N alone only
                // trades throughput away at an exchange rate C sets.
                //
                // The fallback applies until both costs have a sample.
                int YieldInterval()
                {
                    if (avgCaptureMs <= 0 || avgYieldMs <= 0) return 10;
                    return (int)Math.Clamp(Math.Round(
                        avgYieldMs / avgCaptureMs * (1 - yieldOverheadBudget) / yieldOverheadBudget), 1, 240);
                }

                // Reported every few seconds rather than only at the end, so the pacing
                // can be read off a render that gets cancelled part way through.
                void LogPacing()
                {
                    string stages = pacingFrameCount > 0
                        ? $", update {updateSceneMs / pacingFrameCount:F1}ms, render {renderMs / pacingFrameCount:F1}ms, " +
                          $"request {requestMs / pacingFrameCount:F1}ms"
                        : "";

                    // The reader thread's own numbers, per frame it has written, and the
                    // GPU's turnaround: the time from a frame being drawn to its
                    // readback landing. That is the GPU's own cost for a frame, and it
                    // is what the render ends up limited by.
                    string reader = framePipedIndex > 0
                        ? $", reader copy {readerCopyUs / 1000.0 / framePipedIndex:F1}ms, " +
                          $"write {readerWriteUs / 1000.0 / framePipedIndex:F1}ms"
                        : "";

                    string gpu = gpuLatencyCount > 0
                        ? $", gpu latency {gpuLatencyUs / 1000.0 / gpuLatencyCount:F1}ms"
                        : "";

                    UnityEngine.Debug.Log(
                        $"Render yield pacing: player loop {avgYieldMs:F1}ms, capture {avgCaptureMs:F1}ms, " +
                        $"pool wait {avgPoolWaitMs:F1}ms, interval {YieldInterval()} frames, " +
                        $"progress every {(avgYieldMs / yieldOverheadBudget):F0}ms{stages}{reader}{gpu}");

                    updateSceneMs = renderMs = requestMs = 0;
                    pacingFrameCount = 0;

                    Interlocked.Exchange(ref readerCopyUs, 0);
                    Interlocked.Exchange(ref readerWriteUs, 0);
                    Interlocked.Exchange(ref gpuLatencyUs, 0);
                    Interlocked.Exchange(ref gpuLatencyCount, 0);
                }

                // Folds the work done since the last yield into the frame-cost estimate,
                // gives Unity its player loop, and times what that loop cost.
                async Task YieldToPlayerLoop()
                {
                    if (frameYieldIndex > 0)
                    {
                        avgCaptureMs = Smooth(avgCaptureMs, captureTimer.Elapsed.TotalMilliseconds / frameYieldIndex);
                        avgPoolWaitMs = Smooth(avgPoolWaitMs, poolWaitTimer.Elapsed.TotalMilliseconds / frameYieldIndex);
                    }
                    poolWaitTimer.Reset();
                    frameYieldIndex = 0;

                    UpdateProgress();

                    yieldTimer.Restart();
                    await Task.Yield();
                    avgYieldMs = Smooth(avgYieldMs, yieldTimer.Elapsed.TotalMilliseconds);

                    if (renderStopwatch.Elapsed.TotalSeconds - lastPacingLogSec >= 5)
                    {
                        lastPacingLogSec = renderStopwatch.Elapsed.TotalSeconds;
                        LogPacing();
                    }

                    captureTimer.Restart();
                }

                void UpdateScene(int idx)
                {
                    float time = (float)(frameOrigin + idx / (double)frameRate);
                    float audioTime = Mathf.Clamp(time, 0f, songSource.clip.length);

                    // The editor's audio source is deliberately not seeked here. The render
                    // drives the scene from its own clock, and the audio for the output comes
                    // from ffmpeg reading the file directly, so the source has nothing to do
                    // during the render. Writing to it costs a decoder seek on every frame,
                    // and a playing source would also sound the song over the render and set
                    // the per-frame hit sounds off.
                    float sec  = time >= 0f ? audioTime : time;
                    float beat = chartmaker.CurrentSong.Timing.ToBeat(sec);

                    updateSceneTimer.Restart();
                    playerView.UpdateObjects(sec, beat);
                    updateSceneTimer.Stop();
                    updateSceneMs += updateSceneTimer.Elapsed.TotalMilliseconds;
                }

                void CheckErrors()
                {
                    if (FFmpegProcess.HasExited)
                    {
                        rendering = false;
                        throw new Exception("FFmpeg process ended prematurely. Your copy of FFmpeg might not support the selected encoders.");
                    }
                    if (readbackError != null)
                    {
                        rendering = false;
                        throw new Exception(readbackError);
                    }
                    if (brokenPipe)
                    {
                        Exception e = new TaskCanceledException($"Broken pipe to FFmpeg - it may have crashed: \n{pipeError.Message} \n\nTry using another configuration?");
                        ThrowRenderModal(e, rtex, tex);
                        throw e;
                    }
                    if (cancelFlag)
                    {
                        rendering = false;
                        throw new TaskCanceledException("Cancelled");
                    }
                }

                // The frames that have been drawn and whose readback is still out.
                List<CaptureSlot> inFlight = new();

                // Backpressure: the pool is the only source of frame slots, so waiting
                // for one to come free is what keeps the producer in step with ffmpeg.
                // Exactly one slot is rented per loop iteration, and the render thread is
                // the only renter, so a free slot observed here is still free below.
                //
                // This is the only place the render thread can block, and it blocks on
                // the encoder rather than on the GPU: the reader thread hands a slot
                // back once its bytes have reached the pipe.
                async Task<CaptureSlot> WaitForSlotAsync()
                {
                    while (true)
                    {
                        HandOverLandedFrames();

                        if (freeSlots.TryDequeue(out var slot)) return slot;

                        // Waiting for a slot is not capture work. Counting it as such
                        // overstates the cost of a frame, which drags the derived yield
                        // interval down. It is the time the render spends waiting on
                        // the rest of the pipeline -- the reader thread, and through it
                        // the encoder, or the GPU if the GPU is the one behind.
                        captureTimer.Stop();
                        poolWaitTimer.Start();

                        await Task.Yield();

                        poolWaitTimer.Stop();
                        captureTimer.Start();

                        UpdateProgress();
                        // A stalled encoder returns no slots, so this is where a
                        // cancel or an ffmpeg crash has to be noticed -- otherwise the
                        // wait never ends.
                        CheckErrors();
                    }
                }

                // Hands the frames the GPU has finished with over to the reader thread.
                //
                // The GPU works through the queue in order, so the first frame that is
                // not finished holds up the ones behind it.
                void HandOverLandedFrames()
                {
                    while (inFlight.Count > 0)
                    {
                        CaptureSlot slot = inFlight[0];

                        if (slot.HasRequest && !slot.Request.done) break;

                        if (slot.HasRequest && slot.Request.hasError)
                        {
                            // The async readback did not work for this frame, so the
                            // whole render falls back to synchronous ReadPixels from
                            // here on. The frame itself is recovered the same way --
                            // the target still holds its content, and it has not been
                            // redrawn since.
                            UnityEngine.Debug.LogWarning("Async GPU readback failed; falling back to synchronous ReadPixels for the remainder of this render.");
                            useAsyncReadback = false;

                            try
                            {
                                RenderTexture.active = slot.PendingTarget;
                                tex.ReadPixels(rectConfig, 0, 0);
                                FillSlotFromTexture(slot, tex);
                                slot.HasRequest = false;
                            }
                            catch (Exception e)
                            {
                                readbackError = "The GPU readback of a frame failed: " + e.Message;
                                rendering = false;
                                return;
                            }
                        }

                        inFlight.RemoveAt(0);

                        // How long it took for this frame's readback to land after the
                        // frame was drawn. When the pipeline is saturated this is the
                        // GPU's turnaround, and it is what the render ends up limited
                        // by.
                        double latency = (renderStopwatch.Elapsed.TotalSeconds - slot.IssuedAt) * 1000;
                        Interlocked.Add(ref gpuLatencyUs, (long)(latency * 1000));
                        Interlocked.Increment(ref gpuLatencyCount);

                        readerQueue.Enqueue(slot);
                    }
                }

                // Fills a slot from the texture, for the synchronous fallback path.
                //
                // ReadPixels reads the active render target into the texture, which has
                // to happen on the render thread -- it is only legal inside the drawing
                // phase. The reader thread then copies it out and writes it to the pipe
                // like any other frame.
                void FillSlotFromTexture(CaptureSlot slot, Texture2D texture)
                {
                    // The non-generic overload hands back a managed copy, so ask for
                    // the byte view of the texture's own memory instead.
                    NativeArray<byte> raw = texture.GetRawTextureData<byte>();

                    if (bgraSource)
                    {
                        // ReadPixels always hands back RGBA-ordered bytes, while the
                        // pipe expects the device's native BGRA order, so swap the
                        // channels over. Alpha is forced opaque; the encoder ignores
                        // it either way.
                        for (int i = 0; i < raw.Length; i += 4)
                        {
                            slot.Payload[i]     = raw[i + 2];
                            slot.Payload[i + 1] = raw[i + 1];
                            slot.Payload[i + 2] = raw[i];
                            slot.Payload[i + 3] = 255;
                        }
                    }
                    else
                        NativeArray<byte>.Copy(raw, slot.Payload);
                }

                // The target a frame is rendered into. Alternating between two of them
                // keeps a readback of one in flight while the other is drawn into.
                //
                // A target is drawn into again two frames later, by which point the
                // readback taken of it has been queued on the GPU ahead of that draw.
                // The GPU runs the queue in order, so the snapshot still sees the
                // frame it was taken of rather than the one that replaced it.
                RenderTexture TargetFor(int idx) => (idx & 1) == 0 ? rtex : rtexAlt;

                {
                    int warmupStep = Mathf.Max(1, totalFrames / 8);
                    for (int i = 0; i < totalFrames; i += warmupStep)
                    {
                        UpdateScene(i);
                        RenderTexture.active = rtex;
                        _Camera.targetTexture = rtex;
                        _Camera.Render();
                    }

                    captureTimer.Restart();
                    updateSceneMs = 0;
                }

                // The render thread only defines frames. It updates the scene, draws
                // it and hands the slot over; it never waits for the GPU, so the GPU can
                // be many frames behind without stalling anything here.
                while (frameIndex < totalFrames)
                {
                    CaptureSlot slot = await WaitForSlotAsync();

                    UpdateScene(frameIndex);

                    RenderTexture target = TargetFor(frameIndex);

                    renderTimer.Restart();
                    RenderTexture.active = target;
                    _Camera.targetTexture = target;
                    _Camera.Render();
                    renderTimer.Stop();
                    renderMs += renderTimer.Elapsed.TotalMilliseconds;

                    if (useAsyncReadback)
                    {
                        // The payload is a NativeArray this code owns rather than the
                        // engine's per-request buffer, so it stays valid until the slot
                        // is recycled. That is what lets the reader thread take the
                        // frame away from here instead of the payload having to be
                        // copied out before the next request goes out.
                        var payload = slot.Payload;

                        requestTimer.Restart();
                        // Native format, no explicit conversion: asking for a packed
                        // RGB layout here is a driver-side conversion that D3D11 and
                        // Mesa reject outright. The target is ARGB32, so the payload
                        // comes back in 4-byte BGRA (D3D/Metal) or RGBA (GL/Vulkan)
                        // order, which is what the pipe is declared as.
                        slot.Request = AsyncGPUReadback.RequestIntoNativeArray(ref slot.Payload, target, 0);
                        requestTimer.Stop();
                        requestMs += requestTimer.Elapsed.TotalMilliseconds;

                        // The buffer is the right size, so this should not happen -- but
                        // if the request ever replaced it, the old one would be native
                        // memory nobody holds a reference to any more.
                        if (!slot.Payload.Equals(payload)) payload.Dispose();

                        slot.PendingTarget = target;
                        slot.HasRequest = true;
                    }
                    else
                    {
                        // Synchronous fallback (OpenGL ES / unsupported APIs): read the
                        // pixels back on this thread and let the reader thread do the
                        // rest.
                        RenderTexture.active = target;
                        tex.ReadPixels(rectConfig, 0, 0);
                        FillSlotFromTexture(slot, tex);

                        slot.PendingTarget = target;
                        slot.HasRequest = false;
                    }

                    slot.IssuedAt = renderStopwatch.Elapsed.TotalSeconds;
                    inFlight.Add(slot);

                    frameIndex++;
                    frameYieldIndex++;
                    pacingFrameCount++;

                    CheckErrors();

                    if (frameYieldIndex >= YieldInterval() || frameIndex == totalFrames)
                    {
                        await YieldToPlayerLoop();
                    }
                }

                // Everything that was drawn still has to reach the pipe.
                while (inFlight.Count > 0)
                {
                    HandOverLandedFrames();

                    if (inFlight.Count == 0) break;

                    await Task.Yield();
                }

                // Close the input stream to signal end of video data
                rendering = false;
                readerThread.Join();

                loaderPanel.ProgressLabel.text = "Finalizing video...";

                LogPacing();

                // Wait for FFmpeg to finish processing
                if (FFmpegProcess != null && !FFmpegProcess.HasExited)
                {
                    // Wait for FFmpeg to complete, but with timeout
                    bool finished = FFmpegProcess.WaitForExit(30000); // 30 second timeout
                    if (!finished)
                    {
                        UnityEngine.Debug.LogWarning("FFmpeg process timed out, forcing termination");
                        KillFFmpegProcess();
                    }
                }

                // Wait for output reading task to complete
                if (ffmpegTask != null)
                {
                    try
                    {
                        ffmpegTask.Wait(5000); // 5 second timeout
                    }
                    catch (Exception e)
                    {
                        UnityEngine.Debug.LogWarning($"FFmpeg output task error: {e.Message}");
                    }
                }
                QualitySettings.antiAliasing = originalAntiAliasing;

                Close();
                chartmaker.Notify("Render completed!");

                if (Prefs.OpenOnComplete && !string.IsNullOrEmpty(outputPath))
                {
                    Application.OpenURL("file://" + outputPath);
                }
            }
            catch (TaskCanceledException)
            {
                transform.Translate(2 * Screen.height * Vector2.up);
            }
            catch (Exception e)
            {
                UnityEngine.Debug.LogException(e);

                // Prevent the error modal from interfering with the scene when rendering 
                // is interrupted via exiting play mode on unity editor
#if UNITY_EDITOR
                if (!Application.isPlaying) return;
#endif

                transform.Translate(2 * Screen.height * Vector2.up);
                ThrowRenderModal(e, rtex, tex);
            }
            finally
            {
                if (chartmaker.ChartmakerCanvas)
                    chartmaker.ChartmakerCanvas.enabled = chartmakerCanvasWasEnabled;

                EndRenderOverlay(chartmaker);

                chartmaker.RenderInProgress = false;

                if (chartmaker.CurrentSong != null && chartmaker.SongSource != null && chartmaker.SongSource.clip != null)
                    chartmaker.SeekTo(restorePlayhead);

                // The render paused the editor's audio source; hand it back the way it
                // was. A negative playhead is handled by the pre-song clock instead,
                // which starts the source on its own.
                if (songWasPlaying && restorePlayhead >= 0 && chartmaker.SongSource != null)
                    chartmaker.SongSource.Play();

                QualitySettings.vSyncCount = previousVSyncCount;

                KillFFmpegProcess();

                // Killing ffmpeg closes the pipe, which breaks the reader thread out
                // of its write. Waiting for it here keeps it from touching the slot
                // buffers after they are released below.
                readerThread?.Join(2000);

                loaderPanel.SetNoCancelButton();
                chartmaker.Loader.SetActive(false);

                _Camera.targetTexture = null;
                RenderTexture.active = null;

                if (rtex != null)
                {
                    rtex.Release();
                    Destroy(rtex);
                }
                if (rtexAlt != null)
                {
                    rtexAlt.Release();
                    Destroy(rtexAlt);
                }
                if (tex != null)
                {
                    Destroy(tex);
                }

                // The slot buffers are native memory, so they have to be released by
                // hand.
                foreach (var slot in allSlots)
                    if (slot.Payload.IsCreated) slot.Payload.Dispose();

                if (songPcmPath != null && File.Exists(songPcmPath))
                {
                    File.Delete(songPcmPath);
                }
                if (mixedAudioPath != null && File.Exists(mixedAudioPath))
                {
                    File.Delete(mixedAudioPath);
                }

                chartmaker.Loader.SetActive(false);
            }

            IsAnimating = false;
        }

        private void ThrowRenderModal(Exception e, RenderTexture rtex, Texture tex)
        {
            DialogModal errorModal = ModalHolder.main.Spawn<DialogModal>();

            errorModal.SetDialog("Error rendering!", e.Message, new[] { "Retry", "OK" }, i =>
            {
                switch (i)
                {
                    case 0:
                        Render();
                        break;
                    case 1:
                        break;
                }
            });
        }
        
        async Task<ProcessOutput> cmd(string file, string args, Action<string> onLineRead = null) 
        {
            ProcessStartInfo startInfo = new(file)
            {
                Arguments = args,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };

            Process process = new()
            {
                StartInfo = startInfo
            };
            process.Start();

            ProcessOutput output = new();

            await Task.WhenAll(
                Task.Run(() => {
                    string line = "";
                    while ((line = process.StandardOutput.ReadLine()) != null)
                    {
                        onLineRead?.Invoke(line);
                        output.Output += line;
                    }     
                }),
                Task.Run(() => {
                    string line = "";
                    while ((line = process.StandardError.ReadLine()) != null)
                    {
                        onLineRead?.Invoke(line);
                        output.Output += line;
                    }     
                })
            );
            process.WaitForExit();

            output.ExitCode = process.ExitCode;

            process.Dispose();
        
            return output;
        }

        async Task<ProcessOutput> ffmpeg(string args, Action<string> onLineRead = null) 
        {
            return await cmd(Prefs.FFmpegPath, args, onLineRead);
        }

        T SpawnForm<T>(string title = "") where T : FormEntry
            => Formmaker.main.Spawn<T>(FormHolder, title);

        T SpawnForm<T, U>(string title, Func<U> get, Action<U> set) where T : FormEntry<U>
            => Formmaker.main.Spawn<T, U>(FormHolder, title, get, set);

        
        // ETA Stuff
        private System.Diagnostics.Stopwatch renderStopwatch;
        private int lastEtaFrame;
        private float lastEtaUpdateTime;
        private const float ETA_WINDOW_SECONDS = 3f;

        // Initialize ETA tracking (add this at the start of RenderRoutine)
        private void InitializeETATracking()
        {
            renderStopwatch = System.Diagnostics.Stopwatch.StartNew();
            _RecentFrameTimes = new Queue<(float, float)>();
            lastEtaUpdateTime = 0f;
            lastEtaFrame = 0;
        }
        
        private void UpdateETAProgress(int currentFrame, int totalFrames)
        {
            float currentTime = (float)renderStopwatch.Elapsed.TotalSeconds;

            if (currentFrame == lastEtaFrame)
            {
                return;
            }
            
            // Track frame time for moving average
            if (_RecentFrameTimes.Count > 0)
            {
                float frameTime = currentTime - lastEtaUpdateTime;
                int frameCount = currentFrame - lastEtaFrame;
                float msPerFrame = frameTime / frameCount;
                _RecentFrameTimes.Enqueue((currentTime, msPerFrame));
            }
            else
            {
                // First frame, add a reasonable initial estimate
                _RecentFrameTimes.Enqueue((currentTime, 0.1f));
            }

            while (_RecentFrameTimes.Count > 0 && currentTime - _RecentFrameTimes.Peek().time > ETA_WINDOW_SECONDS)
            {
                _RecentFrameTimes.Dequeue();
            }

            lastEtaUpdateTime = currentTime;
            lastEtaFrame = currentFrame;
            
            _EtaString = ETAString(currentFrame, totalFrames, currentTime);
        }

        // Format progress text with ETA information
        private string ETAString(int currentFrame, int totalFrames, float elapsedSeconds)
        {
            float progress = (float)currentFrame / totalFrames;
            
            if (currentFrame < 5 || _RecentFrameTimes.Count == 0)
            {
                // Not enough data for accurate ETA, show basic progress
                return $"{currentFrame} / {totalFrames} | --- fps | --- remaining ";
            }
            
            float averageFrameTime = 0f;
            foreach ((float _, float msPerFrame) in _RecentFrameTimes)
                averageFrameTime += msPerFrame;
            averageFrameTime /= _RecentFrameTimes.Count;

            int remainingFrames = totalFrames - currentFrame;
            float estimatedTimeRemaining = remainingFrames * averageFrameTime;
            
            float currentFPS = _RecentFrameTimes.Count > 0 ? 1f / averageFrameTime : 0f;
            
            string etaText = FormatTimeSpanETA(estimatedTimeRemaining);
            
            return $"{currentFPS:F1} fps | About {etaText} remaining";
        }

        // Helper method to format time spans nicely
        private string FormatTimeSpanETA(float seconds)
        {
            if (seconds < 0) return "---";
            if (seconds > long.MaxValue) return "---";
            
            TimeSpan timeSpan = TimeSpan.FromSeconds(seconds);
            
            if (timeSpan.TotalHours >= 1)
            {
                return $"{(int)timeSpan.TotalHours} hour{(timeSpan.TotalHours >= 2 ? "s" : "")}";
            }
            else if (timeSpan.TotalSeconds >= 57.5)
            {
                return $"{(int)Math.Max(timeSpan.TotalMinutes, 1)} minute{(timeSpan.TotalMinutes >= 2 ? "s" : "")}";
            }
            else if (timeSpan.TotalSeconds >= 2.5)
            {
                return $"{(int)Math.Round(timeSpan.TotalSeconds / 5) * 5} seconds";
            }
            else
            {
                return $"moments";
            }
        }
        
    }

    /// <summary>
    /// A slot in the frame pool: it owns the buffer a frame is read back into, and the
    /// request that fills it.
    /// </summary>
    /// <remarks>
    /// The payload is a NativeArray this code owns rather than the engine's per-request
    /// buffer, so it stays valid until the slot is recycled. That is what lets the
    /// reader thread take a frame away from the render thread instead of the payload
    /// having to be copied out before the next request goes out.
    /// </remarks>
    public class CaptureSlot
    {
        public NativeArray<byte>         Payload;
        public AsyncGPUReadbackRequest  Request;
        public bool                      HasRequest;

        // The target the frame was drawn into, so a failed async readback can be
        // re-read synchronously instead of the render having to be abandoned.
        public RenderTexture            PendingTarget;

        // When the frame was drawn, so the GPU's turnaround can be measured when the
        // readback lands.
        public double                    IssuedAt;
    }

    public enum VideoQualityMode
    {
        Auto,
        FixedBitrate,
        AdaptiveBitrate,
        AdaptiveBitrateCRF,
    }
    
    public enum AudioQualityMode
    {
        Auto,
        FixedBitrate,
    }

    public class RenderPrefs 
    {

        public string FFmpegPath;
        public int    OutputType;

        public Vector2Int Resolution   = new(1024, 800);
        public float      FrameRate    = 30;

        public int              EncoderSpeed = (int)RenderModal.EncoderSpeed.Balanced;
        public VideoQualityMode VideoQualityMode;
        public float            VideoBitRate = 3200;
        public float            VideoQuality = 0.6f;
        public int              VideoCrf;
        public AudioQualityMode AudioQualityMode;
        public int              AudioBitRate = 128;
     
        public string VideoEncoder;
        public string AudioEncoder;
        
        public bool OpenOnComplete = true;
        
        public int AntiAliasing;



        public bool  AddHitSfx    = true;
        public float HitSfxVolume = 60;

        public void Load(Storage storage)
        {
            FFmpegPath = storage.Get("RD:FFmpegPath", FFmpegPath);
            OutputType = storage.Get("RD:OutputType", OutputType);

            Resolution.x = storage.Get("RD:Resolution.X", Resolution.x);
            Resolution.y = storage.Get("RD:Resolution.Y", Resolution.y);
           
            FrameRate    = storage.Get("RD:FrameRate", FrameRate);
            
            EncoderSpeed      = storage.Get("RD:EncoderSpeed", EncoderSpeed);
            VideoQualityMode  = storage.Get("RD:VideoQualityMode", VideoQualityMode);
            VideoQuality      = storage.Get("RD:VideoQuality", VideoQuality);
            VideoBitRate      = storage.Get("RD:VideoBitRate", VideoBitRate);
            VideoCrf          = storage.Get("RD:CrfVal", VideoCrf);
            AudioQualityMode  = storage.Get("RD:AudioQualityMode", AudioQualityMode);
            AudioBitRate = storage.Get("RD:AudioBitRate", AudioBitRate);
            
            VideoEncoder = storage.Get("RD:VideoEncoder", VideoEncoder);
            AudioEncoder = storage.Get("RD:AudioEncoder", AudioEncoder);
            
            OpenOnComplete  = storage.Get("RD:OpenOnComplete", OpenOnComplete);

            AntiAliasing = storage.Get("RD:AntiAliasing", AntiAliasing);

            AddHitSfx    = storage.Get("RD:AddHitSfx", AddHitSfx);
            HitSfxVolume = storage.Get("RD:HitSfxVolume", HitSfxVolume);
        }

        public void Save(Storage storage)
        {
            storage.Set("RD:FFmpegPath", FFmpegPath);
            storage.Set("RD:OutputType", OutputType);

            storage.Set("RD:Resolution.X", Resolution.x);
            storage.Set("RD:Resolution.Y", Resolution.y);
         
            storage.Set("RD:FrameRate", FrameRate);
          
            storage.Set("RD:EncoderSpeed", EncoderSpeed);
            storage.Set("RD:VideoQualityMode", VideoQualityMode);
            storage.Set("RD:VideoQuality", VideoQuality);
            storage.Set("RD:VideoBitRate", VideoBitRate);
            storage.Set("RD:CrfVal", VideoCrf);
            storage.Set("RD:AudioQualityMode", AudioQualityMode);
            storage.Set("RD:AudioBitRate", AudioBitRate);
          
            storage.Set("RD:VideoEncoder", VideoEncoder);
            storage.Set("RD:AudioEncoder", AudioEncoder);
            
            storage.Set("RD:OpenOnComplete", OpenOnComplete);

            storage.Set("RD:AntiAliasing", AntiAliasing);

            storage.Set("RD:AddHitSfx", AddHitSfx);
            storage.Set("RD:HitSfxVolume", HitSfxVolume);
        }
    }

    public class ProcessOutput 
    {
        public string Output = "";
        public int    ExitCode;
    }
}
