import json
import math
import os
import struct
import subprocess
import sys


def run_ffprobe(path):
    cmd = [
        "ffprobe",
        "-v",
        "error",
        "-show_format",
        "-show_streams",
        "-of",
        "json",
        path,
    ]
    out = subprocess.check_output(cmd, text=True)
    return json.loads(out)


def decode_to_float_stereo(path, sample_rate):
    cmd = [
        "ffmpeg",
        "-v",
        "error",
        "-i",
        path,
        "-f",
        "f32le",
        "-ac",
        "2",
        "-ar",
        str(sample_rate),
        "pipe:1",
    ]
    raw = subprocess.check_output(cmd)
    n_samples = len(raw) // 4
    floats = struct.unpack("<" + str(n_samples) + "f", raw)
    left = floats[0::2]
    right = floats[1::2]
    return left, right


def estimate_dominant_freq(samples, sr, target_candidates):
    # Trim leading/trailing silence by finding region where amplitude > 25% of peak
    peak = max((abs(x) for x in samples), default=0.0)
    if peak < 1e-4:
        return 0.0, peak, 0.0

    thresh = peak * 0.25
    start = 0
    while start < len(samples) and abs(samples[start]) < thresh:
        start += 1
    end = len(samples) - 1
    while end > start and abs(samples[end]) < thresh:
        end -= 1

    # Take up to 16384 steady samples from middle of active segment
    seg_len = end - start + 1
    window_n = min(16384, seg_len)
    mid_start = start + max(0, (seg_len - window_n) // 2)
    seg = samples[mid_start : mid_start + window_n]

    # RMS of active segment
    rms = math.sqrt(sum(x * x for x in seg) / max(1, len(seg)))

    # Goertzel energy evaluation over fine grid around expected frequencies + broadband check
    def goertzel_power(freq):
        w = 2.0 * math.pi * freq / sr
        coeff = 2.0 * math.cos(w)
        s0 = 0.0
        s1 = 0.0
        s2 = 0.0
        for x in seg:
            s0 = x + coeff * s1 - s2
            s2 = s1
            s1 = s0
        return s1 * s1 + s2 * s2 - coeff * s1 * s2

    # Coarse scan 100..2000 Hz step 5 Hz plus exact candidates
    freqs = list(range(100, 2001, 5)) + list(target_candidates)
    best_f = 0.0
    best_p = -1.0
    for f in freqs:
        p = goertzel_power(f)
        if p > best_p:
            best_p = p
            best_f = float(f)

    # Fine scan +-4 Hz around best_f in 0.25 Hz steps
    fine_best_f = best_f
    fine_best_p = best_p
    for step in range(-16, 17):
        f = best_f + step * 0.25
        if f <= 0:
            continue
        p = goertzel_power(f)
        if p > fine_best_p:
            fine_best_p = p
            fine_best_f = f

    return fine_best_f, peak, rms


def verify_flac_roundtrip_bit_exact(flac_path):
    # Decode FLAC -> s24le PCM, re-encode to temp FLAC, decode back -> assert 100% identical bytes
    raw1 = subprocess.check_output(
        ["ffmpeg", "-v", "error", "-i", flac_path, "-f", "s24le", "pipe:1"]
    )
    tmp_flac = flac_path + ".roundtrip.flac"
    try:
        meta = run_ffprobe(flac_path)["streams"][0]
        sr = meta["sample_rate"]
        ch = str(meta["channels"])
        subprocess.run(
            [
                "ffmpeg",
                "-v",
                "error",
                "-y",
                "-f",
                "s24le",
                "-ar",
                sr,
                "-ac",
                ch,
                "-i",
                "pipe:0",
                "-c:a",
                "flac",
                "-compression_level",
                "8",
                tmp_flac,
            ],
            input=raw1,
            check=True,
        )
        raw2 = subprocess.check_output(
            ["ffmpeg", "-v", "error", "-i", tmp_flac, "-f", "s24le", "pipe:1"]
        )
        return raw1 == raw2, len(raw1)
    finally:
        if os.path.exists(tmp_flac):
            os.remove(tmp_flac)


def main():
    if len(sys.argv) < 2:
        print("Usage: verify_audio.py <selftest_output_dir>")
        sys.exit(2)

    out_dir = sys.argv[1]
    cases = [
        ("test1_sys_float32.wav", "pcm_f32le", 440.0, 880.0),
        ("test2_app_flac24.flac", "flac", 660.0, 1320.0),
        ("test3_sys_pcm24.wav", "pcm_s24le", 523.25, 1046.5),
    ]

    all_ok = True
    for filename, expected_codec, exp_l, exp_r in cases:
        path = os.path.join(out_dir, filename)
        if not os.path.exists(path):
            print(f"[FAIL] Missing file: {path}")
            all_ok = False
            continue

        info = run_ffprobe(path)
        stream = info["streams"][0]
        codec = stream.get("codec_name")
        sr = int(stream.get("sample_rate", 0))
        ch = int(stream.get("channels", 0))
        dur = float(info["format"].get("duration", 0))
        bits = stream.get("bits_per_raw_sample") or stream.get("bits_per_sample")
        size_kb = os.path.getsize(path) / 1024.0

        left, right = decode_to_float_stereo(path, sr)
        f_l, peak_l, rms_l = estimate_dominant_freq(left, sr, [exp_l, exp_r])
        f_r, peak_r, rms_r = estimate_dominant_freq(right, sr, [exp_l, exp_r])

        codec_ok = codec == expected_codec
        freq_l_ok = abs(f_l - exp_l) <= 3.0
        freq_r_ok = abs(f_r - exp_r) <= 3.0
        amp_ok = peak_l > 0.01 and peak_r > 0.01

        extra = ""
        roundtrip_ok = True
        if codec == "flac":
            roundtrip_ok, pcm_bytes = verify_flac_roundtrip_bit_exact(path)
            extra = f" | FLAC<->PCM24 bit-exact={roundtrip_ok} ({pcm_bytes} raw bytes)"

        passed = codec_ok and freq_l_ok and freq_r_ok and amp_ok and roundtrip_ok
        status = "PASS" if passed else "FAIL"
        if not passed:
            all_ok = False

        print(
            f"[{status}] {filename}: codec={codec} ({bits}-bit), {sr}Hz {ch}ch, "
            f"dur={dur:.2f}s, size={size_kb:.1f}KB | "
            f"L={f_l:.2f}Hz (exp {exp_l}Hz, peak={peak_l:.4f}), "
            f"R={f_r:.2f}Hz (exp {exp_r}Hz, peak={peak_r:.4f}){extra}"
        )

    sys.exit(0 if all_ok else 1)


if __name__ == "__main__":
    main()
