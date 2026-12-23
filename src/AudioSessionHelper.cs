using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace LosslessRecorder
{
    internal sealed class AudioDeviceItem
    {
        public string Id;
        public string Name;
        public bool IsDefault;

        public override string ToString()
        {
            return IsDefault ? ("[默认] " + Name) : Name;
        }
    }

    internal sealed class AudioTargetProcess
    {
        public uint ProcessId;
        public string ProcessName;
        public string DisplayTitle;
        public bool IsPlayingAudio;
        public bool HasAudioSession;

        public override string ToString()
        {
            string tag = IsPlayingAudio ? "[正在发声] " : (HasAudioSession ? "[音频会话] " : "[窗口进程] ");
            if (!string.IsNullOrEmpty(DisplayTitle) && !string.Equals(DisplayTitle, ProcessName, StringComparison.OrdinalIgnoreCase))
            {
                return string.Format("{0}{1} ({2}.exe · PID {3})", tag, DisplayTitle, ProcessName, ProcessId);
            }
            return string.Format("{0}{1}.exe (PID {2})", tag, ProcessName, ProcessId);
        }
    }

    internal sealed class EndpointDiagnostics
    {
        public string DeviceName;
        public AudioFormatInfo MixFormat;
        public float MasterVolumeScalar;
        public bool IsMuted;

        public string HealthSummary
        {
            get
            {
                int volPct = (int)Math.Round(MasterVolumeScalar * 100.0f);
                if (IsMuted)
                {
                    return string.Format("设备已静音 · {0}", MixFormat != null ? MixFormat.Summary : "未知格式");
                }
                if (volPct < 99)
                {
                    return string.Format("主音量 {0}%（建议 100% 避免缩放）· {1}", volPct, MixFormat != null ? MixFormat.Summary : "未知格式");
                }
                return string.Format("无损链路良好（音量 100%）· {0}", MixFormat != null ? MixFormat.Summary : "未知格式");
            }
        }

        public bool IsOptimal
        {
            get { return !IsMuted && MasterVolumeScalar >= 0.99f; }
        }
    }

    internal static class AudioSessionHelper
    {
        public static List<AudioDeviceItem> GetPlaybackDevices()
        {
            List<AudioDeviceItem> result = new List<AudioDeviceItem>();
            IMMDeviceEnumerator enumerator = null;
            IMMDevice defaultDevice = null;
            IMMDeviceCollection collection = null;
            string defaultId = null;

            try
            {
                enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
                if (enumerator.GetDefaultAudioEndpoint(EDataFlow.Render, ERole.Multimedia, out defaultDevice) == 0 && defaultDevice != null)
                {
                    defaultDevice.GetId(out defaultId);
                }

                int hr = enumerator.EnumAudioEndpoints(EDataFlow.Render, WasapiNative.DEVICE_STATE_ACTIVE, out collection);
                if (hr < 0 || collection == null)
                {
                    return result;
                }

                uint count;
                collection.GetCount(out count);
                for (uint i = 0; i < count; i++)
                {
                    IMMDevice dev = null;
                    try
                    {
                        if (collection.Item(i, out dev) == 0 && dev != null)
                        {
                            string id;
                            dev.GetId(out id);
                            string name = GetDeviceFriendlyName(dev);
                            AudioDeviceItem item = new AudioDeviceItem();
                            item.Id = id;
                            item.Name = string.IsNullOrEmpty(name) ? ("播放设备 #" + (i + 1)) : name;
                            item.IsDefault = (defaultId != null && string.Equals(id, defaultId, StringComparison.OrdinalIgnoreCase));
                            result.Add(item);
                        }
                    }
                    finally
                    {
                        ReleaseCom(dev);
                    }
                }

                result.Sort(delegate(AudioDeviceItem a, AudioDeviceItem b)
                {
                    if (a.IsDefault != b.IsDefault) return a.IsDefault ? -1 : 1;
                    return string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase);
                });
            }
            catch
            {
            }
            finally
            {
                ReleaseCom(collection);
                ReleaseCom(defaultDevice);
                ReleaseCom(enumerator);
            }

            return result;
        }

        public static EndpointDiagnostics GetEndpointDiagnostics(string deviceId)
        {
            EndpointDiagnostics diag = new EndpointDiagnostics();
            diag.DeviceName = "默认播放设备";
            diag.MasterVolumeScalar = 1.0f;

            IMMDeviceEnumerator enumerator = null;
            IMMDevice device = null;
            IAudioClient audioClient = null;
            IAudioEndpointVolume endpointVolume = null;
            IntPtr pMixFormat = IntPtr.Zero;

            try
            {
                enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
                int hr = string.IsNullOrEmpty(deviceId)
                    ? enumerator.GetDefaultAudioEndpoint(EDataFlow.Render, ERole.Multimedia, out device)
                    : enumerator.GetDevice(deviceId, out device);

                if (hr < 0 || device == null)
                {
                    return diag;
                }

                diag.DeviceName = GetDeviceFriendlyName(device);

                Guid iidClient = WasapiNative.IID_IAudioClient;
                object objClient;
                if (device.Activate(ref iidClient, WasapiNative.CLSCTX_ALL, IntPtr.Zero, out objClient) == 0 && objClient != null)
                {
                    audioClient = (IAudioClient)objClient;
                    if (audioClient.GetMixFormat(out pMixFormat) == 0 && pMixFormat != IntPtr.Zero)
                    {
                        diag.MixFormat = WasapiNative.ParseWaveFormat(pMixFormat);
                    }
                }

                Guid iidVol = WasapiNative.IID_IAudioEndpointVolume;
                object objVol;
                if (device.Activate(ref iidVol, WasapiNative.CLSCTX_ALL, IntPtr.Zero, out objVol) == 0 && objVol != null)
                {
                    endpointVolume = (IAudioEndpointVolume)objVol;
                    float vol;
                    bool muted;
                    if (endpointVolume.GetMasterVolumeLevelScalar(out vol) == 0)
                    {
                        diag.MasterVolumeScalar = vol;
                    }
                    if (endpointVolume.GetMute(out muted) == 0)
                    {
                        diag.IsMuted = muted;
                    }
                }
            }
            catch
            {
            }
            finally
            {
                if (pMixFormat != IntPtr.Zero) Marshal.FreeCoTaskMem(pMixFormat);
                ReleaseCom(endpointVolume);
                ReleaseCom(audioClient);
                ReleaseCom(device);
                ReleaseCom(enumerator);
            }

            return diag;
        }

        public static List<AudioTargetProcess> GetCandidateProcesses(string deviceId)
        {
            Dictionary<uint, AudioTargetProcess> byPid = new Dictionary<uint, AudioTargetProcess>();
            uint currentPid = (uint)Process.GetCurrentProcess().Id;

            // 1. Enumerate active WASAPI audio sessions on the selected/default device
            IMMDeviceEnumerator enumerator = null;
            IMMDevice device = null;
            IAudioSessionManager2 sessionManager = null;
            IAudioSessionEnumerator sessionEnum = null;

            try
            {
                enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
                int hr = string.IsNullOrEmpty(deviceId)
                    ? enumerator.GetDefaultAudioEndpoint(EDataFlow.Render, ERole.Multimedia, out device)
                    : enumerator.GetDevice(deviceId, out device);

                if (hr == 0 && device != null)
                {
                    Guid iidMgr = WasapiNative.IID_IAudioSessionManager2;
                    object objMgr;
                    if (device.Activate(ref iidMgr, WasapiNative.CLSCTX_ALL, IntPtr.Zero, out objMgr) == 0 && objMgr != null)
                    {
                        sessionManager = (IAudioSessionManager2)objMgr;
                        if (sessionManager.GetSessionEnumerator(out sessionEnum) == 0 && sessionEnum != null)
                        {
                            int count;
                            sessionEnum.GetCount(out count);
                            for (int i = 0; i < count; i++)
                            {
                                IAudioSessionControl ctrl = null;
                                try
                                {
                                    if (sessionEnum.GetSession(i, out ctrl) == 0 && ctrl != null)
                                    {
                                        IAudioSessionControl2 ctrl2 = ctrl as IAudioSessionControl2;
                                        if (ctrl2 == null) continue;

                                        if (ctrl2.IsSystemSoundsSession() == 0) continue;

                                        uint pid;
                                        if (ctrl2.GetProcessId(out pid) != 0 || pid == 0 || pid == currentPid) continue;

                                        AudioSessionState state;
                                        ctrl2.GetState(out state);
                                        if (state == AudioSessionState.Expired) continue;

                                        bool active = (state == AudioSessionState.Active);
                                        AudioTargetProcess existing;
                                        if (byPid.TryGetValue(pid, out existing))
                                        {
                                            existing.IsPlayingAudio = existing.IsPlayingAudio || active;
                                            existing.HasAudioSession = true;
                                        }
                                        else
                                        {
                                            AudioTargetProcess entry = BuildProcessEntry(pid, active, true);
                                            if (entry != null)
                                            {
                                                byPid[pid] = entry;
                                            }
                                        }
                                    }
                                }
                                finally
                                {
                                    ReleaseCom(ctrl);
                                }
                            }
                        }
                    }
                }
            }
            catch
            {
            }
            finally
            {
                ReleaseCom(sessionEnum);
                ReleaseCom(sessionManager);
                ReleaseCom(device);
                ReleaseCom(enumerator);
            }

            // 2. Also add visible windowed GUI apps so users can pick an app BEFORE hitting Play
            try
            {
                Process[] procs = Process.GetProcesses();
                for (int i = 0; i < procs.Length; i++)
                {
                    Process p = procs[i];
                    try
                    {
                        uint pid = (uint)p.Id;
                        if (pid == currentPid || byPid.ContainsKey(pid)) continue;
                        if (p.MainWindowHandle == IntPtr.Zero) continue;
                        string title = p.MainWindowTitle;
                        if (string.IsNullOrWhiteSpace(title)) continue;

                        AudioTargetProcess entry = new AudioTargetProcess();
                        entry.ProcessId = pid;
                        entry.ProcessName = p.ProcessName;
                        entry.DisplayTitle = Truncate(title.Trim(), 34);
                        entry.IsPlayingAudio = false;
                        entry.HasAudioSession = false;
                        byPid[pid] = entry;
                    }
                    catch
                    {
                    }
                    finally
                    {
                        p.Dispose();
                    }
                }
            }
            catch
            {
            }

            List<AudioTargetProcess> list = new List<AudioTargetProcess>(byPid.Values);
            list.Sort(delegate(AudioTargetProcess a, AudioTargetProcess b)
            {
                if (a.IsPlayingAudio != b.IsPlayingAudio) return a.IsPlayingAudio ? -1 : 1;
                if (a.HasAudioSession != b.HasAudioSession) return a.HasAudioSession ? -1 : 1;
                return string.Compare(a.ProcessName, b.ProcessName, StringComparison.OrdinalIgnoreCase);
            });
            return list;
        }

        private static AudioTargetProcess BuildProcessEntry(uint pid, bool isPlaying, bool hasSession)
        {
            try
            {
                using (Process p = Process.GetProcessById((int)pid))
                {
                    AudioTargetProcess entry = new AudioTargetProcess();
                    entry.ProcessId = pid;
                    entry.ProcessName = p.ProcessName;
                    string title = null;
                    try
                    {
                        if (!string.IsNullOrWhiteSpace(p.MainWindowTitle))
                        {
                            title = p.MainWindowTitle.Trim();
                        }
                    }
                    catch
                    {
                    }

                    if (string.IsNullOrEmpty(title))
                    {
                        try
                        {
                            if (p.MainModule != null && p.MainModule.FileVersionInfo != null &&
                                !string.IsNullOrWhiteSpace(p.MainModule.FileVersionInfo.FileDescription))
                            {
                                title = p.MainModule.FileVersionInfo.FileDescription.Trim();
                            }
                        }
                        catch
                        {
                        }
                    }

                    entry.DisplayTitle = Truncate(string.IsNullOrEmpty(title) ? p.ProcessName : title, 34);
                    entry.IsPlayingAudio = isPlaying;
                    entry.HasAudioSession = hasSession;
                    return entry;
                }
            }
            catch
            {
                return null;
            }
        }

        public static string GetDeviceFriendlyName(IMMDevice device)
        {
            IPropertyStore store = null;
            PropVariant pv = new PropVariant();
            try
            {
                if (device.OpenPropertyStore(WasapiNative.STGM_READ, out store) == 0 && store != null)
                {
                    PropertyKey key = WasapiNative.PKEY_Device_FriendlyName;
                    if (store.GetValue(ref key, out pv) == 0 && pv.vt == WasapiNative.VT_LPWSTR && pv.pointerValue != IntPtr.Zero)
                    {
                        return Marshal.PtrToStringUni(pv.pointerValue);
                    }
                }
            }
            catch
            {
            }
            finally
            {
                WasapiNative.PropVariantClear(ref pv);
                ReleaseCom(store);
            }
            return "未知播放设备";
        }

        public static string FindFfmpegPath()
        {
            // 1. Check PATH
            string envPath = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
            string[] dirs = envPath.Split(new char[] { ';' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < dirs.Length; i++)
            {
                try
                {
                    string candidate = Path.Combine(dirs[i].Trim(), "ffmpeg.exe");
                    if (File.Exists(candidate)) return candidate;
                }
                catch
                {
                }
            }

            // 2. Check next to our executable
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string localFfmpeg = Path.Combine(baseDir, "ffmpeg.exe");
            if (File.Exists(localFfmpeg)) return localFfmpeg;

            // 3. Check WinGet Packages directory
            try
            {
                string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                string wingetRoot = Path.Combine(localAppData, "Microsoft", "WinGet", "Packages");
                if (Directory.Exists(wingetRoot))
                {
                    string[] matches = Directory.GetFiles(wingetRoot, "ffmpeg.exe", SearchOption.AllDirectories);
                    if (matches.Length > 0) return matches[0];
                }
            }
            catch
            {
            }

            // 4. Common install folders
            string[] commonPaths = new string[]
            {
                @"C:\ffmpeg\bin\ffmpeg.exe",
                @"C:\Program Files\ffmpeg\bin\ffmpeg.exe",
                @"C:\Program Files (x86)\ffmpeg\bin\ffmpeg.exe"
            };
            for (int i = 0; i < commonPaths.Length; i++)
            {
                if (File.Exists(commonPaths[i])) return commonPaths[i];
            }

            return null;
        }

        private static string Truncate(string text, int maxLen)
        {
            if (string.IsNullOrEmpty(text) || text.Length <= maxLen) return text;
            return text.Substring(0, maxLen - 1) + "…";
        }

        public static void ReleaseCom(object obj)
        {
            if (obj != null && Marshal.IsComObject(obj))
            {
                try { Marshal.ReleaseComObject(obj); } catch { }
            }
        }
    }
}
