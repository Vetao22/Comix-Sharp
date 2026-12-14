namespace ComixRecomp.Sound;

/// <summary>
/// Converts native ~53,267 Hz stereo audio into the target output rate (e.g. 48,000 Hz)
/// using cubic Hermite interpolation (Remastered) or zero-order/linear (Original),
/// plus a DC-blocking high-pass filter.
/// </summary>
internal sealed class Resampler
{
    private readonly double _ratio; // source samples per output sample
    private double _frac;
    private float _l0, _l1, _l2, _l3;
    private float _r0, _r1, _r2, _r3;

    // DC blocker state
    private float _dcPrevInL, _dcPrevOutL;
    private float _dcPrevInR, _dcPrevOutR;

    public Resampler(double sourceRate, int outputRate)
    {
        _ratio = sourceRate / Math.Max(8000, outputRate);
    }

    public void Reset()
    {
        _frac = 0;
        _l0 = _l1 = _l2 = _l3 = 0;
        _r0 = _r1 = _r2 = _r3 = 0;
        _dcPrevInL = _dcPrevOutL = 0;
        _dcPrevInR = _dcPrevOutR = 0;
    }

    public int PushNativeSample(float left, float right, bool remastered, Span<float> outRing, ref int writePos, int mask, ref int count)
    {
        _l0 = _l1; _l1 = _l2; _l2 = _l3; _l3 = left;
        _r0 = _r1; _r1 = _r2; _r2 = _r3; _r3 = right;

        int produced = 0;
        while (_frac < 1.0)
        {
            float t = (float)_frac;
            float ol, or;
            if (remastered)
            {
                ol = Hermite(_l0, _l1, _l2, _l3, t);
                or = Hermite(_r0, _r1, _r2, _r3, t);
            }
            else
            {
                ol = _l1 + (_l2 - _l1) * t;
                or = _r1 + (_r2 - _r1) * t;
            }

            // DC blocker (~5 Hz)
            float fl = ol - _dcPrevInL + 0.9993f * _dcPrevOutL;
            _dcPrevInL = ol; _dcPrevOutL = fl;
            float fr = or - _dcPrevInR + 0.9993f * _dcPrevOutR;
            _dcPrevInR = or; _dcPrevOutR = fr;

            if (count + 2 <= outRing.Length)
            {
                outRing[writePos & mask] = fl;
                outRing[(writePos + 1) & mask] = fr;
                writePos = (writePos + 2) & mask;
                count += 2;
                produced++;
            }
            _frac += _ratio;
        }
        _frac -= 1.0;
        return produced;
    }

    private static float Hermite(float y0, float y1, float y2, float y3, float t)
    {
        float c0 = y1;
        float c1 = 0.5f * (y2 - y0);
        float c2 = y0 - 2.5f * y1 + 2f * y2 - 0.5f * y3;
        float c3 = 0.5f * (y3 - y0) + 1.5f * (y1 - y2);
        return ((c3 * t + c2) * t + c1) * t + c0;
    }
}
