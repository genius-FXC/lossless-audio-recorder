using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace LosslessRecorder
{
    internal enum CaptureMode
    {
        SystemDevice = 0,
        SingleProcess = 1
    }

    internal sealed class RecorderTelemetry
    {
        public float PeakLeft;
        public float PeakRight;
        public bool Clipped;
        public TimeSpan Duration;
        public long BytesWritten;
        public AudioFormatInfo ActiveFormat;
        public string OutputPath;
        public string Notice;
    }

    internal sealed class LoopbackRecorder : IDisposable
    {
        private sealed class ProcessActivationHandler : IActivateAudioInterfaceCompletionHandler, IAgileObject, IDisposable
        {
            private readonly ManualResetEventSlim _done = new ManualResetEventSlim(false);
            public int ActivateHResult;
            public IAudioClient ActivatedClient;

            public int ActivateCompleted(IActivateAudioInterfaceAsyncOperation activateOperation)
            {
                try
                {
                    object obj;
                    int hr;
                    int opHr = activateOperation.GetActivateResult(out hr, out obj);
                    ActivateHResult = (opHr < 0) ? opHr : hr;
                    if (ActivateHResult >= 0 && obj != null)
                    {
                        ActivatedClient = (IAudioClient)obj;
                    }
                }
                catch (Exception ex)
                {
                    ActivateHResult = Marshal.GetHRForException(ex);
                }
                finally
                {
                    _done.Set();
                }
                return 0;
            }

            public bool Wait(int timeoutMs)
            {
                return _done.Wait(timeoutMs);
            }

            public void Dispose()
            {
                _done.Dispose();
            }
        }

        private Thread _captureThread;
        private volatile bool _stopRequested;
        private volatile bool _paused;
        private volatile bool _isRecording;
        private ManualResetEventSlim _startedEvent;
        private Exception _startupException;

        private readonly object _telemetryLock = new object();
        private float _latestPeakL;
        private float _latestPeakR;
        private bool _clippedEver;
        private long _capturedFrames;
        private long _bytesWritten;
        private AudioFormatInfo _activeFormat;
        private string _activeOutputPath;
        private string _noticeMessage;

        public event Action<Exception> RecordingError;
        public event Action<string> RecordingStopped;

        public bool IsRecording { get { return _isRecording; } }
        public bool IsPaused { get { return _paused; } }
        public string ActiveOutputPath { get { return _activeOutputPath; } }
        public AudioFormatInfo ActiveFormat { get { return _activeFormat; } }

        public void Start(
            CaptureMode mode,
            string deviceId,
            uint targetProcessId,
            OutputLosslessFormat outputFormat,
            string outputDirectory,
            string customFileName)
        {
            if (_isRecording)
            {
                throw new InvalidOperationException("当前正在录音中。");
            }

            _stopRequested = false;
            _paused = false;
            _startupException = null;
            _clippedEver = false;
            _capturedFrames = 0;
            _bytesWritten = 0;
            _latestPeakL = 0f;
            _latestPeakR = 0f;
            _noticeMessage = null;
            _startedEvent = new ManualResetEventSlim(false);

            _captureThread = new Thread(delegate()
            {
                CaptureLoop(mode, deviceId, targetProcessId, outputFormat, outputDirectory, customFileName);
            });
            _captureThread.Name = "WASAPI-Lossless-Capture";
            _captureThread.IsBackground = true;
            _captureThread.Priority = ThreadPriority.AboveNormal;
            // MTA apartment is required for reliable ActivateAudioInterfaceAsync & COM callbacks
            _captureThread.SetApartmentState(ApartmentState.MTA);
            _captureThread.Start();

            if (!_startedEvent.Wait(8000))
            {
                _stopRequested = true;
                throw new TimeoutException("初始化 Windows WASAPI 音频采集超时。");
            }

            if (_startupException != null)
            {
                throw new InvalidOperationException(_startupException.Message, _startupException);
            }
        }

        public void TogglePause()
        {
            if (_isRecording)
            {
                _paused = !_paused;
            }
        }

        public void SetPaused(bool paused)
        {
            if (_isRecording)
            {
                _paused = paused;
            }
        }

        public string Stop()
        {
            if (!_isRecording && _captureThread == null)
            {
                return _activeOutputPath;
            }

            _stopRequested = true;
            Thread t = _captureThread;
            if (t != null && t.IsAlive)
            {
                t.Join(15000);
            }
            _captureThread = null;
            return _activeOutputPath;
        }

        public RecorderTelemetry GetTelemetry()
        {
            RecorderTelemetry t = new RecorderTelemetry();
            lock (_telemetryLock)
            {
                t.PeakLeft = _latestPeakL;
                t.PeakRight = _latestPeakR;
                t.Clipped = _clippedEver;
                t.BytesWritten = _bytesWritten;
                t.ActiveFormat = _activeFormat;
                t.OutputPath = _activeOutputPath;
                t.Notice = _noticeMessage;
                if (_activeFormat != null && _activeFormat.SampleRate > 0)
                {
                    t.Duration = TimeSpan.FromSeconds((double)_capturedFrames / _activeFormat.SampleRate);
                }
            }
            return t;
        }

        private void CaptureLoop(
            CaptureMode mode,
            string deviceId,
            uint targetProcessId,
            OutputLosslessFormat outputFormat,
            string outputDirectory,
            string customFileName)
        {
            IMMDeviceEnumerator enumerator = null;
            IMMDevice device = null;
            IAudioClient captureClientObj = null;
            IAudioCaptureClient captureService = null;
            IAudioClient silentRenderClient = null;
            IAudioRenderClient silentRenderService = null;
            ILosslessAudioWriter writer = null;
            AutoResetEvent audioReadyEvent = null;
            IntPtr pMixFormat = IntPtr.Zero;
            IntPtr pCustomFormat = IntPtr.Zero;
            string finalPath = null;
            bool startedSignaled = false;

            try
            {
                enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
                int hr = string.IsNullOrEmpty(deviceId)
                    ? enumerator.GetDefaultAudioEndpoint(EDataFlow.Render, ERole.Multimedia, out device)
                    : enumerator.GetDevice(deviceId, out device);
                WasapiNative.ThrowIfFailed(hr, "获取 Windows 播放设备");

                AudioFormatInfo formatInfo;
                uint silentRenderBufferFrames = 0;

                if (mode == CaptureMode.SystemDevice)
                {
                    // Activate loopback capture client on selected playback endpoint
                    Guid iidClient = WasapiNative.IID_IAudioClient;
                    object objClient;
                    WasapiNative.ThrowIfFailed(
                        device.Activate(ref iidClient, WasapiNative.CLSCTX_ALL, IntPtr.Zero, out objClient),
                        "激活 WASAPI AudioClient");
                    captureClientObj = (IAudioClient)objClient;

                    WasapiNative.ThrowIfFailed(captureClientObj.GetMixFormat(out pMixFormat), "读取设备原生音频格式");
                    formatInfo = WasapiNative.ParseWaveFormat(pMixFormat);

                    // 200ms capture buffer for rock-solid zero-drop recording
                    long hnsBufferDuration = 2000000;
                    WasapiNative.ThrowIfFailed(
                        captureClientObj.Initialize(
                            AudioClientShareMode.Shared,
                            (uint)AudioClientStreamFlags.Loopback,
                            hnsBufferDuration,
                            0,
                            pMixFormat,
                            IntPtr.Zero),
                        "初始化 WASAPI 整机环回捕获");

                    // Start silent render keep-alive client on the same device so WASAPI keeps pumping frames during silence
                    object objRender;
                    if (device.Activate(ref iidClient, WasapiNative.CLSCTX_ALL, IntPtr.Zero, out objRender) == 0 && objRender != null)
                    {
                        silentRenderClient = (IAudioClient)objRender;
                        if (silentRenderClient.Initialize(AudioClientShareMode.Shared, 0, 1000000, 0, pMixFormat, IntPtr.Zero) == 0)
                        {
                            silentRenderClient.GetBufferSize(out silentRenderBufferFrames);
                            Guid iidRender = WasapiNative.IID_IAudioRenderClient;
                            object objRenderSvc;
                            if (silentRenderClient.GetService(ref iidRender, out objRenderSvc) == 0 && objRenderSvc != null)
                            {
                                silentRenderService = (IAudioRenderClient)objRenderSvc;
                                IntPtr pBuf;
                                if (silentRenderService.GetBuffer(silentRenderBufferFrames, out pBuf) == 0)
                                {
                                    silentRenderService.ReleaseBuffer(silentRenderBufferFrames, (uint)AudioClientBufferFlags.Silent);
                                }
                                silentRenderClient.Start();
                            }
                        }
                    }
                }
                else
                {
                    if (targetProcessId == 0)
                    {
                        throw new InvalidOperationException("请先选择一个要录制的应用程序进程。");
                    }

                    // Query the playback device's native mix format so we record at native sample rate with zero unnecessary SRC
                    Guid iidClient = WasapiNative.IID_IAudioClient;
                    object probeObj;
                    AudioFormatInfo deviceFormat = null;
                    if (device.Activate(ref iidClient, WasapiNative.CLSCTX_ALL, IntPtr.Zero, out probeObj) == 0 && probeObj != null)
                    {
                        IAudioClient probeClient = (IAudioClient)probeObj;
                        try
                        {
                            if (probeClient.GetMixFormat(out pMixFormat) == 0 && pMixFormat != IntPtr.Zero)
                            {
                                deviceFormat = WasapiNative.ParseWaveFormat(pMixFormat);
                            }
                        }
                        finally
                        {
                            AudioSessionHelper.ReleaseCom(probeClient);
                        }
                    }

                    int targetRate = (deviceFormat != null && deviceFormat.SampleRate > 0) ? deviceFormat.SampleRate : 48000;
                    int targetChannels = (deviceFormat != null && deviceFormat.Channels >= 1 && deviceFormat.Channels <= 2) ? deviceFormat.Channels : 2;

                    captureClientObj = ActivateProcessLoopbackClient(targetProcessId);

                    // Build 32-bit IEEE Float WAVEFORMATEX matching native device sample rate
                    WaveFormatEx wf = new WaveFormatEx();
                    wf.wFormatTag = WasapiNative.WAVE_FORMAT_IEEE_FLOAT;
                    wf.nChannels = (ushort)targetChannels;
                    wf.nSamplesPerSec = (uint)targetRate;
                    wf.wBitsPerSample = 32;
                    wf.nBlockAlign = (ushort)(targetChannels * 4);
                    wf.nAvgBytesPerSec = (uint)(targetRate * wf.nBlockAlign);
                    wf.cbSize = 0;

                    pCustomFormat = Marshal.AllocCoTaskMem(Marshal.SizeOf(typeof(WaveFormatEx)));
                    Marshal.StructureToPtr(wf, pCustomFormat, false);

                    audioReadyEvent = new AutoResetEvent(false);

                    uint flags = (uint)(AudioClientStreamFlags.Loopback | AudioClientStreamFlags.EventCallback);
                    int initHr = captureClientObj.Initialize(
                        AudioClientShareMode.Shared,
                        flags,
                        0,
                        0,
                        pCustomFormat,
                        IntPtr.Zero);

                    if (initHr < 0)
                    {
                        // Retry with AutoConvertPcm if OS build requires explicit format conversion flag
                        flags = (uint)(AudioClientStreamFlags.Loopback | AudioClientStreamFlags.EventCallback |
                                       AudioClientStreamFlags.AutoConvertPcm | AudioClientStreamFlags.SrcDefaultQuality);
                        initHr = captureClientObj.Initialize(
                            AudioClientShareMode.Shared,
                            flags,
                            0,
                            0,
                            pCustomFormat,
                            IntPtr.Zero);
                    }
                    WasapiNative.ThrowIfFailed(initHr, "初始化单进程 WASAPI Process Loopback");
                    WasapiNative.ThrowIfFailed(captureClientObj.SetEventHandle(audioReadyEvent.SafeWaitHandle.DangerousGetHandle()), "设置音频回调事件");

                    formatInfo = new AudioFormatInfo();
                    formatInfo.SampleRate = targetRate;
                    formatInfo.Channels = targetChannels;
                    formatInfo.BitsPerSample = 32;
                    formatInfo.BlockAlign = wf.nBlockAlign;
                    formatInfo.IsFloat = true;
                    formatInfo.ChannelMask = (targetChannels == 1) ? 0x4u : 0x3u;
                }

                // Obtain IAudioCaptureClient
                Guid iidCap = WasapiNative.IID_IAudioCaptureClient;
                object objCap;
                WasapiNative.ThrowIfFailed(captureClientObj.GetService(ref iidCap, out objCap), "获取 IAudioCaptureClient");
                captureService = (IAudioCaptureClient)objCap;

                // Create lossless output writer
                string fallbackNotice = null;
                finalPath = BuildOutputPath(outputDirectory, customFileName, outputFormat, mode);
                writer = CreateWriter(finalPath, formatInfo, outputFormat, out finalPath, out fallbackNotice);

                lock (_telemetryLock)
                {
                    _activeFormat = formatInfo;
                    _activeOutputPath = finalPath;
                    _noticeMessage = fallbackNotice;
                }

                WasapiNative.ThrowIfFailed(captureClientObj.Start(), "启动 WASAPI 捕获流");
                _isRecording = true;
                _startedEvent.Set();
                startedSignaled = true;

                byte[] copyBuffer = new byte[65536];
                byte[] zeroBuffer = new byte[65536];

                while (!_stopRequested)
                {
                    if (audioReadyEvent != null)
                    {
                        audioReadyEvent.WaitOne(20);
                    }
                    else
                    {
                        // Keep silent render stream topped up
                        if (silentRenderClient != null && silentRenderService != null && silentRenderBufferFrames > 0)
                        {
                            uint padding;
                            if (silentRenderClient.GetCurrentPadding(out padding) == 0 && padding < silentRenderBufferFrames)
                            {
                                uint framesAvail = silentRenderBufferFrames - padding;
                                if (framesAvail > 0)
                                {
                                    IntPtr pRender;
                                    if (silentRenderService.GetBuffer(framesAvail, out pRender) == 0)
                                    {
                                        silentRenderService.ReleaseBuffer(framesAvail, (uint)AudioClientBufferFlags.Silent);
                                    }
                                }
                            }
                        }
                        Thread.Sleep(10);
                    }

                    uint packetFrames;
                    while (captureService.GetNextPacketSize(out packetFrames) == 0 && packetFrames > 0)
                    {
                        IntPtr pData;
                        uint numFrames;
                        uint dwFlags;
                        ulong devPos;
                        ulong qpcPos;

                        int getHr = captureService.GetBuffer(out pData, out numFrames, out dwFlags, out devPos, out qpcPos);
                        if (getHr != 0)
                        {
                            break;
                        }

                        try
                        {
                            int byteCount = (int)numFrames * formatInfo.BlockAlign;
                            bool isSilent = (dwFlags & (uint)AudioClientBufferFlags.Silent) != 0;

                            if (_paused)
                            {
                                lock (_telemetryLock)
                                {
                                    _latestPeakL = 0f;
                                    _latestPeakR = 0f;
                                }
                            }
                            else if (byteCount > 0)
                            {
                                if (isSilent || pData == IntPtr.Zero)
                                {
                                    if (zeroBuffer.Length < byteCount)
                                    {
                                        zeroBuffer = new byte[Math.Max(byteCount, zeroBuffer.Length * 2)];
                                    }
                                    writer.WriteFrames(zeroBuffer, byteCount, (int)numFrames);
                                    lock (_telemetryLock)
                                    {
                                        _latestPeakL *= 0.6f;
                                        _latestPeakR *= 0.6f;
                                        _capturedFrames += numFrames;
                                        _bytesWritten = writer.BytesWritten;
                                    }
                                }
                                else
                                {
                                    if (copyBuffer.Length < byteCount)
                                    {
                                        copyBuffer = new byte[Math.Max(byteCount, copyBuffer.Length * 2)];
                                    }
                                    Marshal.Copy(pData, copyBuffer, 0, byteCount);

                                    float pl, pr;
                                    bool clip;
                                    PcmSampleConverter.MeasurePeaks(copyBuffer, byteCount, formatInfo, out pl, out pr, out clip);
                                    writer.WriteFrames(copyBuffer, byteCount, (int)numFrames);

                                    lock (_telemetryLock)
                                    {
                                        _latestPeakL = Math.Max(pl, _latestPeakL * 0.65f);
                                        _latestPeakR = Math.Max(pr, _latestPeakR * 0.65f);
                                        if (clip) _clippedEver = true;
                                        _capturedFrames += numFrames;
                                        _bytesWritten = writer.BytesWritten;
                                    }
                                }
                            }
                        }
                        finally
                        {
                            captureService.ReleaseBuffer(numFrames);
                        }
                    }
                }

                try { captureClientObj.Stop(); } catch { }
                if (silentRenderClient != null) { try { silentRenderClient.Stop(); } catch { } }
                writer.FinalizeFile();

                lock (_telemetryLock)
                {
                    _bytesWritten = writer.BytesWritten;
                }
            }
            catch (Exception ex)
            {
                if (!startedSignaled)
                {
                    _startupException = ex;
                    _startedEvent.Set();
                }
                else
                {
                    Action<Exception> handler = RecordingError;
                    if (handler != null) handler(ex);
                }
            }
            finally
            {
                _isRecording = false;
                if (writer != null) { try { writer.Dispose(); } catch { } }
                if (audioReadyEvent != null) { try { audioReadyEvent.Dispose(); } catch { } }
                if (pMixFormat != IntPtr.Zero) Marshal.FreeCoTaskMem(pMixFormat);
                if (pCustomFormat != IntPtr.Zero) Marshal.FreeCoTaskMem(pCustomFormat);
                AudioSessionHelper.ReleaseCom(silentRenderService);
                AudioSessionHelper.ReleaseCom(silentRenderClient);
                AudioSessionHelper.ReleaseCom(captureService);
                AudioSessionHelper.ReleaseCom(captureClientObj);
                AudioSessionHelper.ReleaseCom(device);
                AudioSessionHelper.ReleaseCom(enumerator);

                if (startedSignaled)
                {
                    Action<string> stopped = RecordingStopped;
                    if (stopped != null) stopped(finalPath);
                }
            }
        }

        private static IAudioClient ActivateProcessLoopbackClient(uint targetProcessId)
        {
            AudioClientActivationParams actParams = new AudioClientActivationParams();
            actParams.ActivationType = AudioClientActivationType.ProcessLoopback;
            actParams.ProcessLoopbackParams = new AudioClientProcessLoopbackParams();
            actParams.ProcessLoopbackParams.TargetProcessId = targetProcessId;
            actParams.ProcessLoopbackParams.ProcessLoopbackMode = ProcessLoopbackMode.IncludeTargetProcessTree;

            int paramsSize = Marshal.SizeOf(typeof(AudioClientActivationParams));
            IntPtr pActParams = Marshal.AllocCoTaskMem(paramsSize);
            IntPtr pPropVar = IntPtr.Zero;
            IActivateAudioInterfaceAsyncOperation asyncOp = null;

            using (ProcessActivationHandler handler = new ProcessActivationHandler())
            {
                try
                {
                    Marshal.StructureToPtr(actParams, pActParams, false);

                    PropVariant pv = new PropVariant();
                    pv.vt = WasapiNative.VT_BLOB;
                    pv.blobSize = (uint)paramsSize;
                    pv.blobData = pActParams;

                    pPropVar = Marshal.AllocCoTaskMem(Marshal.SizeOf(typeof(PropVariant)));
                    Marshal.StructureToPtr(pv, pPropVar, false);

                    Guid iid = WasapiNative.IID_IAudioClient;
                    int hr = WasapiNative.ActivateAudioInterfaceAsync(
                        WasapiNative.VIRTUAL_AUDIO_DEVICE_PROCESS_LOOPBACK,
                        ref iid,
                        pPropVar,
                        handler,
                        out asyncOp);
                    WasapiNative.ThrowIfFailed(hr, "调用 ActivateAudioInterfaceAsync (Process Loopback)");

                    if (!handler.Wait(5000))
                    {
                        throw new TimeoutException("单进程音频捕获接口激活超时（需要 Windows 10 Build 20348 / Windows 11）。");
                    }

                    WasapiNative.ThrowIfFailed(handler.ActivateHResult, "完成 Process Loopback 激活");
                    if (handler.ActivatedClient == null)
                    {
                        throw new InvalidOperationException("Process Loopback 未返回有效的 IAudioClient。");
                    }
                    return handler.ActivatedClient;
                }
                finally
                {
                    AudioSessionHelper.ReleaseCom(asyncOp);
                    if (pPropVar != IntPtr.Zero) Marshal.FreeCoTaskMem(pPropVar);
                    if (pActParams != IntPtr.Zero) Marshal.FreeCoTaskMem(pActParams);
                }
            }
        }

        private static string BuildOutputPath(
            string outputDirectory,
            string customFileName,
            OutputLosslessFormat format,
            CaptureMode mode)
        {
            if (string.IsNullOrWhiteSpace(outputDirectory))
            {
                outputDirectory = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.MyMusic),
                    "LosslessRecordings");
            }
            if (!Directory.Exists(outputDirectory))
            {
                Directory.CreateDirectory(outputDirectory);
            }

            string ext = (format == OutputLosslessFormat.Flac24Bit) ? ".flac" : ".wav";
            if (!string.IsNullOrWhiteSpace(customFileName))
            {
                string safe = customFileName;
                if (!safe.EndsWith(ext, StringComparison.OrdinalIgnoreCase))
                {
                    safe += ext;
                }
                return Path.Combine(outputDirectory, safe);
            }

            string prefix = (mode == CaptureMode.SingleProcess) ? "AppRec" : "SysRec";
            string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
            return Path.Combine(outputDirectory, string.Format("{0}_{1}{2}", prefix, stamp, ext));
        }

        private static ILosslessAudioWriter CreateWriter(
            string requestedPath,
            AudioFormatInfo fmt,
            OutputLosslessFormat outputFormat,
            out string actualPath,
            out string notice)
        {
            notice = null;
            actualPath = requestedPath;

            if (outputFormat == OutputLosslessFormat.Flac24Bit)
            {
                string ffmpeg = AudioSessionHelper.FindFfmpegPath();
                if (!string.IsNullOrEmpty(ffmpeg))
                {
                    return new FlacFfmpegWriter(requestedPath, fmt, ffmpeg);
                }

                // Graceful lossless fallback if FFmpeg is missing
                actualPath = Path.ChangeExtension(requestedPath, ".wav");
                notice = "未检测到 FFmpeg，已自动回退为 24-bit 无损 WAV 保存。";
                return new WavLosslessWriter(actualPath, fmt, false);
            }

            bool asFloat32 = (outputFormat == OutputLosslessFormat.Wav32BitFloat);
            return new WavLosslessWriter(requestedPath, fmt, asFloat32);
        }

        public void Dispose()
        {
            Stop();
            if (_startedEvent != null)
            {
                _startedEvent.Dispose();
                _startedEvent = null;
            }
        }
    }
}
