using System;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace LosslessRecorder
{
    internal enum OutputLosslessFormat
    {
        Flac24Bit = 0,
        Wav32BitFloat = 1,
        Wav24BitPcm = 2
    }

    internal interface ILosslessAudioWriter : IDisposable
    {
        string OutputPath { get; }
        long BytesWritten { get; }
        long TotalFramesWritten { get; }
        void WriteFrames(byte[] rawBuffer, int byteCount, int frameCount);
        void FinalizeFile();
    }

    internal static class PcmSampleConverter
    {
        // Converts incoming WASAPI PCM/Float bytes into 24-bit signed little-endian PCM (s24le)
        public static int ConvertToPcm24(
            byte[] src,
            int srcBytes,
            AudioFormatInfo fmt,
            ref byte[] dst,
            out float peakLeft,
            out float peakRight,
            out bool clipped)
        {
            peakLeft = 0f;
            peakRight = 0f;
            clipped = false;

            int bytesPerSample = fmt.BitsPerSample / 8;
            int totalSamples = srcBytes / bytesPerSample;
            int neededBytes = totalSamples * 3;
            if (dst == null || dst.Length < neededBytes)
            {
                dst = new byte[Math.Max(neededBytes, 65536)];
            }

            int channels = Math.Max(1, fmt.Channels);
            int dstPos = 0;

            if (fmt.IsFloat && fmt.BitsPerSample == 32)
            {
                for (int i = 0; i < totalSamples; i++)
                {
                    float sample = BitConverter.ToSingle(src, i * 4);
                    float abs = Math.Abs(sample);
                    if (abs > 1.0f) clipped = true;

                    int ch = i % channels;
                    if (ch == 0 && abs > peakLeft) peakLeft = abs;
                    else if (ch == 1 && abs > peakRight) peakRight = abs;

                    double clamped = sample;
                    if (clamped > 1.0) clamped = 1.0;
                    else if (clamped < -1.0) clamped = -1.0;

                    int v = (int)Math.Round(clamped * 8388607.0);
                    if (v > 8388607) v = 8388607;
                    else if (v < -8388608) v = -8388608;

                    dst[dstPos++] = (byte)(v & 0xFF);
                    dst[dstPos++] = (byte)((v >> 8) & 0xFF);
                    dst[dstPos++] = (byte)((v >> 16) & 0xFF);
                }
            }
            else if (!fmt.IsFloat && fmt.BitsPerSample == 16)
            {
                for (int i = 0; i < totalSamples; i++)
                {
                    short s16 = BitConverter.ToInt16(src, i * 2);
                    float abs = Math.Abs(s16 / 32768.0f);
                    int ch = i % channels;
                    if (ch == 0 && abs > peakLeft) peakLeft = abs;
                    else if (ch == 1 && abs > peakRight) peakRight = abs;

                    int v = ((int)s16) << 8;
                    dst[dstPos++] = (byte)(v & 0xFF);
                    dst[dstPos++] = (byte)((v >> 8) & 0xFF);
                    dst[dstPos++] = (byte)((v >> 16) & 0xFF);
                }
            }
            else if (!fmt.IsFloat && fmt.BitsPerSample == 24)
            {
                for (int i = 0; i < totalSamples; i++)
                {
                    int off = i * 3;
                    int b0 = src[off];
                    int b1 = src[off + 1];
                    int b2 = src[off + 2];
                    int v = b0 | (b1 << 8) | ((sbyte)b2 << 16);
                    float abs = Math.Abs(v / 8388608.0f);
                    int ch = i % channels;
                    if (ch == 0 && abs > peakLeft) peakLeft = abs;
                    else if (ch == 1 && abs > peakRight) peakRight = abs;

                    dst[dstPos++] = (byte)b0;
                    dst[dstPos++] = (byte)b1;
                    dst[dstPos++] = (byte)b2;
                }
            }
            else if (!fmt.IsFloat && fmt.BitsPerSample == 32)
            {
                for (int i = 0; i < totalSamples; i++)
                {
                    int s32 = BitConverter.ToInt32(src, i * 4);
                    float abs = Math.Abs(s32 / 2147483648.0f);
                    int ch = i % channels;
                    if (ch == 0 && abs > peakLeft) peakLeft = abs;
                    else if (ch == 1 && abs > peakRight) peakRight = abs;

                    int v = s32 >> 8;
                    dst[dstPos++] = (byte)(v & 0xFF);
                    dst[dstPos++] = (byte)((v >> 8) & 0xFF);
                    dst[dstPos++] = (byte)((v >> 16) & 0xFF);
                }
            }
            else
            {
                throw new NotSupportedException("不支持的源采样格式: " + fmt.Summary);
            }

            if (channels == 1)
            {
                peakRight = peakLeft;
            }
            return dstPos;
        }

        public static void MeasurePeaks(
            byte[] src,
            int srcBytes,
            AudioFormatInfo fmt,
            out float peakLeft,
            out float peakRight,
            out bool clipped)
        {
            peakLeft = 0f;
            peakRight = 0f;
            clipped = false;
            int bytesPerSample = Math.Max(1, fmt.BitsPerSample / 8);
            int totalSamples = srcBytes / bytesPerSample;
            int channels = Math.Max(1, fmt.Channels);

            if (fmt.IsFloat && fmt.BitsPerSample == 32)
            {
                for (int i = 0; i < totalSamples; i++)
                {
                    float sample = BitConverter.ToSingle(src, i * 4);
                    float abs = Math.Abs(sample);
                    if (abs > 1.0f) clipped = true;
                    int ch = i % channels;
                    if (ch == 0 && abs > peakLeft) peakLeft = abs;
                    else if (ch == 1 && abs > peakRight) peakRight = abs;
                }
            }
            else if (!fmt.IsFloat && fmt.BitsPerSample == 16)
            {
                for (int i = 0; i < totalSamples; i++)
                {
                    float abs = Math.Abs(BitConverter.ToInt16(src, i * 2) / 32768.0f);
                    int ch = i % channels;
                    if (ch == 0 && abs > peakLeft) peakLeft = abs;
                    else if (ch == 1 && abs > peakRight) peakRight = abs;
                }
            }
            else if (!fmt.IsFloat && fmt.BitsPerSample == 24)
            {
                for (int i = 0; i < totalSamples; i++)
                {
                    int off = i * 3;
                    int v = src[off] | (src[off + 1] << 8) | ((sbyte)src[off + 2] << 16);
                    float abs = Math.Abs(v / 8388608.0f);
                    int ch = i % channels;
                    if (ch == 0 && abs > peakLeft) peakLeft = abs;
                    else if (ch == 1 && abs > peakRight) peakRight = abs;
                }
            }

            if (channels == 1) peakRight = peakLeft;
        }
    }

    internal sealed class WavLosslessWriter : ILosslessAudioWriter
    {
        private readonly string _path;
        private readonly AudioFormatInfo _sourceFormat;
        private readonly bool _asFloat32;
        private readonly FileStream _stream;
        private readonly BinaryWriter _writer;
        private readonly long _riffSizePos;
        private readonly long _factSamplesPos;
        private readonly long _dataSizePos;
        private byte[] _pcm24Scratch;
        private long _dataBytesWritten;
        private long _totalFramesWritten;
        private bool _finalized;
        private bool _disposed;

        public string OutputPath { get { return _path; } }
        public long BytesWritten { get { return _dataBytesWritten + (_asFloat32 ? 58L : 44L); } }
        public long TotalFramesWritten { get { return _totalFramesWritten; } }

        public WavLosslessWriter(string outputPath, AudioFormatInfo sourceFormat, bool asFloat32)
        {
            _path = outputPath;
            _sourceFormat = sourceFormat;
            _asFloat32 = asFloat32 && sourceFormat.IsFloat && sourceFormat.BitsPerSample == 32;

            string dir = Path.GetDirectoryName(outputPath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }

            _stream = new FileStream(outputPath, FileMode.Create, FileAccess.ReadWrite, FileShare.Read, 65536);
            _writer = new BinaryWriter(_stream, Encoding.ASCII, true);

            ushort channels = (ushort)sourceFormat.Channels;
            uint sampleRate = (uint)sourceFormat.SampleRate;
            ushort bitsPerSample = _asFloat32 ? (ushort)32 : (ushort)24;
            ushort blockAlign = (ushort)(channels * (bitsPerSample / 8));
            uint byteRate = sampleRate * blockAlign;

            // RIFF header
            _writer.Write(Encoding.ASCII.GetBytes("RIFF"));
            _riffSizePos = _stream.Position;
            _writer.Write((uint)0);
            _writer.Write(Encoding.ASCII.GetBytes("WAVE"));

            // fmt chunk
            _writer.Write(Encoding.ASCII.GetBytes("fmt "));
            if (_asFloat32)
            {
                _writer.Write((uint)18); // fmt chunk size with cbSize=0
                _writer.Write(WasapiNative.WAVE_FORMAT_IEEE_FLOAT);
                _writer.Write(channels);
                _writer.Write(sampleRate);
                _writer.Write(byteRate);
                _writer.Write(blockAlign);
                _writer.Write(bitsPerSample);
                _writer.Write((ushort)0);

                // fact chunk (required by RIFF WAVE spec for non-PCM format 3)
                _writer.Write(Encoding.ASCII.GetBytes("fact"));
                _writer.Write((uint)4);
                _factSamplesPos = _stream.Position;
                _writer.Write((uint)0);
            }
            else
            {
                _writer.Write((uint)16);
                _writer.Write(WasapiNative.WAVE_FORMAT_PCM);
                _writer.Write(channels);
                _writer.Write(sampleRate);
                _writer.Write(byteRate);
                _writer.Write(blockAlign);
                _writer.Write(bitsPerSample);
                _factSamplesPos = -1;
            }

            // data chunk
            _writer.Write(Encoding.ASCII.GetBytes("data"));
            _dataSizePos = _stream.Position;
            _writer.Write((uint)0);
            _writer.Flush();
        }

        public void WriteFrames(byte[] rawBuffer, int byteCount, int frameCount)
        {
            if (_finalized || _disposed || byteCount <= 0) return;

            if (_asFloat32)
            {
                // Pure 0-conversion direct bit-dump of WASAPI 32-bit IEEE Float samples
                _stream.Write(rawBuffer, 0, byteCount);
                _dataBytesWritten += byteCount;
            }
            else
            {
                float pl, pr;
                bool clip;
                int outBytes = PcmSampleConverter.ConvertToPcm24(rawBuffer, byteCount, _sourceFormat, ref _pcm24Scratch, out pl, out pr, out clip);
                _stream.Write(_pcm24Scratch, 0, outBytes);
                _dataBytesWritten += outBytes;
            }

            _totalFramesWritten += frameCount;
        }

        public void FinalizeFile()
        {
            if (_finalized || _disposed) return;
            _finalized = true;

            // Pad odd-sized data chunk per RIFF specification
            if ((_dataBytesWritten & 1L) != 0)
            {
                _stream.WriteByte(0);
            }

            _stream.Flush();
            long fileLength = _stream.Length;
            uint riffSize = (uint)Math.Min((ulong)(fileLength - 8L), (ulong)uint.MaxValue);
            uint dataSize = (uint)Math.Min((ulong)_dataBytesWritten, (ulong)uint.MaxValue);

            _stream.Seek(_riffSizePos, SeekOrigin.Begin);
            _writer.Write(riffSize);

            if (_factSamplesPos >= 0)
            {
                uint sampleFrames = (uint)Math.Min((ulong)_totalFramesWritten, (ulong)uint.MaxValue);
                _stream.Seek(_factSamplesPos, SeekOrigin.Begin);
                _writer.Write(sampleFrames);
            }

            _stream.Seek(_dataSizePos, SeekOrigin.Begin);
            _writer.Write(dataSize);
            _writer.Flush();
            _stream.Flush();
        }

        public void Dispose()
        {
            if (_disposed) return;
            try
            {
                FinalizeFile();
            }
            catch
            {
            }
            _disposed = true;
            try { _writer.Dispose(); } catch { }
            try { _stream.Dispose(); } catch { }
        }
    }

    internal sealed class FlacFfmpegWriter : ILosslessAudioWriter
    {
        private readonly string _path;
        private readonly AudioFormatInfo _sourceFormat;
        private readonly Process _ffmpeg;
        private readonly Stream _stdin;
        private readonly StringBuilder _stderrLog = new StringBuilder();
        private byte[] _pcm24Scratch;
        private long _totalFramesWritten;
        private bool _finalized;
        private bool _disposed;

        public string OutputPath { get { return _path; } }
        public long TotalFramesWritten { get { return _totalFramesWritten; } }

        public long BytesWritten
        {
            get
            {
                try
                {
                    if (File.Exists(_path))
                    {
                        return new FileInfo(_path).Length;
                    }
                }
                catch
                {
                }
                return 0;
            }
        }

        public FlacFfmpegWriter(string outputPath, AudioFormatInfo sourceFormat, string ffmpegPath)
        {
            _path = outputPath;
            _sourceFormat = sourceFormat;

            string dir = Path.GetDirectoryName(outputPath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }

            // Stream lossless 24-bit signed PCM directly into FFmpeg FLAC encoder (compression level 5)
            // Zero temp file, zero resampling, zero lossy compression.
            string args = string.Format(
                "-hide_banner -loglevel error -y -f s24le -ar {0} -ac {1} -i pipe:0 -c:a flac -compression_level 5 \"{2}\"",
                sourceFormat.SampleRate,
                sourceFormat.Channels,
                outputPath);

            ProcessStartInfo psi = new ProcessStartInfo();
            psi.FileName = ffmpegPath;
            psi.Arguments = args;
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardInput = true;
            psi.RedirectStandardError = true;

            _ffmpeg = new Process();
            _ffmpeg.StartInfo = psi;
            _ffmpeg.ErrorDataReceived += delegate(object sender, DataReceivedEventArgs e)
            {
                if (!string.IsNullOrEmpty(e.Data))
                {
                    lock (_stderrLog)
                    {
                        _stderrLog.AppendLine(e.Data);
                    }
                }
            };

            if (!_ffmpeg.Start())
            {
                throw new InvalidOperationException("无法启动 FFmpeg FLAC 编码器。");
            }

            _ffmpeg.BeginErrorReadLine();
            _stdin = _ffmpeg.StandardInput.BaseStream;
        }

        public void WriteFrames(byte[] rawBuffer, int byteCount, int frameCount)
        {
            if (_finalized || _disposed || byteCount <= 0) return;

            float pl, pr;
            bool clip;
            int outBytes = PcmSampleConverter.ConvertToPcm24(rawBuffer, byteCount, _sourceFormat, ref _pcm24Scratch, out pl, out pr, out clip);
            _stdin.Write(_pcm24Scratch, 0, outBytes);
            _totalFramesWritten += frameCount;
        }

        public void FinalizeFile()
        {
            if (_finalized || _disposed) return;
            _finalized = true;

            try
            {
                _stdin.Flush();
                _stdin.Close();
            }
            catch
            {
            }

            if (!_ffmpeg.WaitForExit(15000))
            {
                try { _ffmpeg.Kill(); } catch { }
                throw new TimeoutException("等待 FFmpeg 完成 FLAC 封装超时。");
            }

            if (_ffmpeg.ExitCode != 0)
            {
                string err;
                lock (_stderrLog) { err = _stderrLog.ToString().Trim(); }
                throw new InvalidOperationException(string.Format("FFmpeg FLAC 编码异常 (退出码 {0}): {1}", _ffmpeg.ExitCode, err));
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            try
            {
                FinalizeFile();
            }
            catch
            {
            }
            _disposed = true;
            try { _ffmpeg.Dispose(); } catch { }
        }
    }
}
