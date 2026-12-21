namespace ComixRecomp.Sound;

public sealed class SoundEnhancements
{
    public bool Remastered { get; set; } = true;
    public float MasterVolume { get; set; } = 0.85f;
    public float StereoWidth { get; set; } = 0.35f;
    public float Reverb { get; set; } = 0.15f;
    public float BassBoost { get; set; } = 0.2f;
    public float FmVolume { get; set; } = 1.0f;
    public float PsgVolume { get; set; } = 0.6f;
    public bool SeparateSfxChannels { get; set; } = true;
}

/// <summary>
/// Post-processing stage for Genesis audio:
/// - Original mode: Model 1 Genesis ~3.4 kHz low-pass filter.
/// - Remastered mode: bass shelf (~120 Hz), mid/side stereo widening, subtle room reverb, soft-clip limiter.
/// </summary>
internal sealed class Enhancer
{
    // Comb filter lengths (~29ms, 37ms, 41ms, 43ms at 48kHz)
    private readonly float[] _comb0L, _comb1L, _comb2L, _comb3L;
    private readonly float[] _comb0R, _comb1R, _comb2R, _comb3R;
    private int _p0, _p1, _p2, _p3;
    private float _lpL, _lpR;          // Model-1 low-pass
    private float _bassL, _bassR;      // Low-shelf ~120 Hz state
    private float _m1Alpha;
    private float _bassAlpha;

    public Enhancer(int sampleRate)
    {
        double scale = Math.Max(8000, sampleRate) / 48000.0;
        int n0 = Math.Max(16, (int)(1399 * scale));
        int n1 = Math.Max(16, (int)(1777 * scale));
        int n2 = Math.Max(16, (int)(1973 * scale));
        int n3 = Math.Max(16, (int)(2089 * scale));
        _comb0L = new float[n0]; _comb0R = new float[n0];
        _comb1L = new float[n1]; _comb1R = new float[n1];
        _comb2L = new float[n2]; _comb2R = new float[n2];
        _comb3L = new float[n3]; _comb3R = new float[n3];

        float dt = 1f / Math.Max(8000, sampleRate);
        _m1Alpha = dt / (1f / (2f * MathF.PI * 3400f) + dt);
        _bassAlpha = dt / (1f / (2f * MathF.PI * 120f) + dt);
    }

    public void Reset()
    {
        Array.Clear(_comb0L); Array.Clear(_comb1L); Array.Clear(_comb2L); Array.Clear(_comb3L);
        Array.Clear(_comb0R); Array.Clear(_comb1R); Array.Clear(_comb2R); Array.Clear(_comb3R);
        _p0 = _p1 = _p2 = _p3 = 0;
        _lpL = _lpR = _bassL = _bassR = 0;
    }

    public void ProcessSample(ref float l, ref float r, SoundEnhancements cfg)
    {
        if (!cfg.Remastered)
        {
            // Model 1 Genesis low-pass + mild ladder quantization feel
            _lpL += _m1Alpha * (l - _lpL);
            _lpR += _m1Alpha * (r - _lpR);
            l = Math.Clamp(_lpL * cfg.MasterVolume, -1f, 1f);
            r = Math.Clamp(_lpR * cfg.MasterVolume, -1f, 1f);
            return;
        }

        // 1) Low-shelf bass boost (~120 Hz)
        _bassL += _bassAlpha * (l - _bassL);
        _bassR += _bassAlpha * (r - _bassR);
        float bass = Math.Clamp(cfg.BassBoost, 0f, 1f) * 0.65f;
        l += _bassL * bass;
        r += _bassR * bass;

        // 2) Mid/Side stereo widening
        float width = 1f + Math.Clamp(cfg.StereoWidth, 0f, 1f) * 0.9f;
        float mid = 0.5f * (l + r);
        float side = 0.5f * (l - r) * width;
        l = mid + side;
        r = mid - side;

        // 3) Subtle room reverb (4 parallel damped combs)
        float revAmt = Math.Clamp(cfg.Reverb, 0f, 1f);
        if (revAmt > 0.001f)
        {
            float fb = 0.58f;
            float c0l = _comb0L[_p0], c0r = _comb0R[_p0];
            float c1l = _comb1L[_p1], c1r = _comb1R[_p1];
            float c2l = _comb2L[_p2], c2r = _comb2R[_p2];
            float c3l = _comb3L[_p3], c3r = _comb3R[_p3];

            _comb0L[_p0] = l + c0l * fb; _comb0R[_p0] = r + c0r * fb;
            _comb1L[_p1] = r + c1l * fb; _comb1R[_p1] = l + c1r * fb;
            _comb2L[_p2] = l + c2l * fb; _comb2R[_p2] = r + c2r * fb;
            _comb3L[_p3] = r + c3l * fb; _comb3R[_p3] = l + c3r * fb;

            if (++_p0 >= _comb0L.Length) _p0 = 0;
            if (++_p1 >= _comb1L.Length) _p1 = 0;
            if (++_p2 >= _comb2L.Length) _p2 = 0;
            if (++_p3 >= _comb3L.Length) _p3 = 0;

            float wetL = (c0l + c1l + c2l + c3l) * 0.25f;
            float wetR = (c0r + c1r + c2r + c3r) * 0.25f;
            l += wetL * (revAmt * 0.35f);
            r += wetR * (revAmt * 0.35f);
        }

        // 4) Master gain + soft-clip limiter
        l = MathF.Tanh(l * cfg.MasterVolume);
        r = MathF.Tanh(r * cfg.MasterVolume);
    }
}
