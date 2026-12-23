using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace LosslessRecorder
{
    internal static class SelfTestRunner
    {
        // Plays a very gentle (-24 dBFS) pure stereo sine tone via WASAPI shared render for automated verification
        public static int RunTonePlayer(double freqL, double freqR, int durationMs)
        {
            IMMDeviceEnumerator enumerator = null;
            IMMDevice device = null;
            IAudioClient client = null;
            IAudioRenderClient render = null;
            IntPtr pMixFormat = IntPtr.Zero;

            try
            {
                enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
                WasapiNative.ThrowIfFailed(
                    enumerator.GetDefaultAudioEndpoint(EDataFlow.Render, ERole.Multimedia, out device),
                    "TonePlayer: GetDefaultAudioEndpoint");

                Guid iidClient = WasapiNative.IID_IAudioClient;
                object objClient;
                WasapiNative.ThrowIfFailed(
                    device.Activate(ref iidClient, WasapiNative.CLSCTX_ALL, IntPtr.Zero, out objClient),
                    "TonePlayer: Activate IAudioClient");
                client = (IAudioClient)objClient;

                WasapiNative.ThrowIfFailed(client.GetMixFormat(out pMixFormat), "TonePlayer: GetMixFormat");
                AudioFormatInfo fmt = WasapiNative.ParseWaveFormat(pMixFormat);

                WasapiNative.ThrowIfFailed(
                    client.Initialize(AudioClientShareMode.Shared, 0, 1000000, 0, pMixFormat, IntPtr.Zero),
                    "TonePlayer: Initialize");

                uint bufferFrames;
                client.GetBufferSize(out bufferFrames);

                Guid iidRender = WasapiNative.IID_IAudioRenderClient;
                object objRender;
                WasapiNative.ThrowIfFailed(client.GetService(ref iidRender, out objRender), "TonePlayer: GetService");
                render = (IAudioRenderClient)objRender;

                double amplitude = 0.063; // ~ -24 dBFS (very gentle audible tone, crystal-clear digital SNR)
                long totalTargetFrames = (long)(fmt.SampleRate * (durationMs / 1000.0));
                long writtenFrames = 0;
                float[] floatScratch = null;
                byte[] byteScratch = null;

                WasapiNative.ThrowIfFailed(client.Start(), "TonePlayer: Start");

                while (writtenFrames < totalTargetFrames)
                {
                    uint padding;
                    if (client.GetCurrentPadding(out padding) != 0) break;
                    uint avail = bufferFrames - padding;
                    if (avail == 0)
                    {
                        Thread.Sleep(5);
                        continue;
                    }

                    uint toWrite = (uint)Math.Min((long)avail, totalTargetFrames - writtenFrames);
                    IntPtr pBuf;
                    if (render.GetBuffer(toWrite, out pBuf) != 0) break;

                    int samples = (int)toWrite * fmt.Channels;
                    if (fmt.IsFloat && fmt.BitsPerSample == 32)
                    {
                        if (floatScratch == null || floatScratch.Length < samples)
                        {
                            floatScratch = new float[samples];
                        }
                        for (uint f = 0; f < toWrite; f++)
                        {
                            double t = (double)(writtenFrames + f) / fmt.SampleRate;
                            float l = (float)(amplitude * Math.Sin(2.0 * Math.PI * freqL * t));
                            float r = (float)(amplitude * Math.Sin(2.0 * Math.PI * freqR * t));
                            int baseIdx = (int)f * fmt.Channels;
                            floatScratch[baseIdx] = l;
                            if (fmt.Channels >= 2) floatScratch[baseIdx + 1] = r;
                            for (int c = 2; c < fmt.Channels; c++) floatScratch[baseIdx + c] = 0f;
                        }
                        Marshal.Copy(floatScratch, 0, pBuf, samples);
                    }
                    else
                    {
                        int bytes = (int)toWrite * fmt.BlockAlign;
                        if (byteScratch == null || byteScratch.Length < bytes) byteScratch = new byte[bytes];
                        Array.Clear(byteScratch, 0, bytes);
                        Marshal.Copy(byteScratch, 0, pBuf, bytes);
                    }

                    render.ReleaseBuffer(toWrite, 0);
                    writtenFrames += toWrite;
                    Thread.Sleep(5);
                }

                Thread.Sleep(150);
                client.Stop();
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("TonePlayer error: " + ex.Message);
                return 2;
            }
            finally
            {
                if (pMixFormat != IntPtr.Zero) Marshal.FreeCoTaskMem(pMixFormat);
                AudioSessionHelper.ReleaseCom(render);
                AudioSessionHelper.ReleaseCom(client);
                AudioSessionHelper.ReleaseCom(device);
                AudioSessionHelper.ReleaseCom(enumerator);
            }
        }

        public static int RunSelfTest(string outDir)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(outDir))
                {
                    outDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "selftest_output");
                }
                if (!Directory.Exists(outDir)) Directory.CreateDirectory(outDir);

                Console.WriteLine("=== LosslessRecorder Self-Test ===");
                List<AudioDeviceItem> devices = AudioSessionHelper.GetPlaybackDevices();
                Console.WriteLine("Playback devices found: " + devices.Count);
                for (int i = 0; i < devices.Count; i++)
                {
                    Console.WriteLine("  - " + devices[i].ToString());
                }

                EndpointDiagnostics diag = AudioSessionHelper.GetEndpointDiagnostics(null);
                Console.WriteLine("Default Endpoint: " + diag.DeviceName);
                Console.WriteLine("Diagnostics: " + diag.HealthSummary);
                Console.WriteLine("FFmpeg: " + (AudioSessionHelper.FindFfmpegPath() ?? "NOT FOUND"));

                string exePath = Process.GetCurrentProcess().MainModule.FileName;

                // Test 1: System Device WASAPI Loopback -> WAV 32-bit Float (440 Hz L / 880 Hz R)
                Console.WriteLine("\n[Test 1] System Device Loopback -> WAV 32-bit Float...");
                using (LoopbackRecorder rec1 = new LoopbackRecorder())
                {
                    rec1.Start(CaptureMode.SystemDevice, null, 0, OutputLosslessFormat.Wav32BitFloat, outDir, "test1_sys_float32.wav");
                    using (Process tone1 = StartToneChild(exePath, 440, 880, 1200))
                    {
                        tone1.WaitForExit(5000);
                    }
                    Thread.Sleep(150);
                    string f1 = rec1.Stop();
                    Console.WriteLine("  Saved: " + f1 + " (" + new FileInfo(f1).Length + " bytes)");
                }

                // Test 2: Single-Process WASAPI Process Loopback -> FLAC 24-bit (660 Hz L / 1320 Hz R)
                Console.WriteLine("\n[Test 2] Per-Process WASAPI Loopback -> FLAC 24-bit...");
                using (Process tone2 = StartToneChild(exePath, 660, 1320, 1800))
                {
                    Thread.Sleep(150); // let child initialize audio stream
                    using (LoopbackRecorder rec2 = new LoopbackRecorder())
                    {
                        rec2.Start(CaptureMode.SingleProcess, null, (uint)tone2.Id, OutputLosslessFormat.Flac24Bit, outDir, "test2_app_flac24.flac");
                        tone2.WaitForExit(6000);
                        Thread.Sleep(150);
                        string f2 = rec2.Stop();
                        Console.WriteLine("  Saved: " + f2 + " (" + new FileInfo(f2).Length + " bytes)");
                    }
                }

                // Test 3: System Device WASAPI Loopback -> WAV 24-bit PCM (523.25 Hz L / 1046.5 Hz R)
                Console.WriteLine("\n[Test 3] System Device Loopback -> WAV 24-bit PCM...");
                using (LoopbackRecorder rec3 = new LoopbackRecorder())
                {
                    rec3.Start(CaptureMode.SystemDevice, null, 0, OutputLosslessFormat.Wav24BitPcm, outDir, "test3_sys_pcm24.wav");
                    using (Process tone3 = StartToneChild(exePath, 523.25, 1046.5, 1000))
                    {
                        tone3.WaitForExit(5000);
                    }
                    Thread.Sleep(150);
                    string f3 = rec3.Stop();
                    Console.WriteLine("  Saved: " + f3 + " (" + new FileInfo(f3).Length + " bytes)");
                }

                Console.WriteLine("\nALL SELF-TESTS COMPLETED SUCCESSFULLY.");
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("SELF-TEST FAILED: " + ex.ToString());
                return 1;
            }
        }

        private static Process StartToneChild(string exePath, double freqL, double freqR, int durationMs)
        {
            ProcessStartInfo psi = new ProcessStartInfo();
            psi.FileName = exePath;
            psi.Arguments = string.Format("--play-tone {0} {1} {2}",
                freqL.ToString(System.Globalization.CultureInfo.InvariantCulture),
                freqR.ToString(System.Globalization.CultureInfo.InvariantCulture),
                durationMs);
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            return Process.Start(psi);
        }
    }
}
