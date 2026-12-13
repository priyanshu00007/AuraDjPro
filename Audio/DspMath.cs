namespace AuraDJPro.Audio;

public enum BiquadType
{
    LowPass,
    HighPass,
    LowShelf,
    HighShelf,
    Peaking
}

public sealed class StereoBiquad
{
    private double _a0 = 1, _a1, _a2, _b0 = 1, _b1, _b2;
    private double _z1L, _z2L, _z1R, _z2R;

    public void SetCoefficients(BiquadType type, double sampleRate, double freq, double q, double gainDb = 0)
    {
        freq = Math.Clamp(freq, 15.0, sampleRate * 0.45);
        double w0 = 2.0 * Math.PI * freq / sampleRate;
        double cosW0 = Math.Cos(w0);
        double sinW0 = Math.Sin(w0);
        double alpha = sinW0 / (2.0 * Math.Max(0.1, q));
        double A = Math.Pow(10.0, gainDb / 40.0);

        double b0 = 1, b1 = 0, b2 = 0, a0 = 1, a1 = 0, a2 = 0;

        switch (type)
        {
            case BiquadType.LowPass:
                b0 = (1.0 - cosW0) / 2.0;
                b1 = 1.0 - cosW0;
                b2 = b0;
                a0 = 1.0 + alpha;
                a1 = -2.0 * cosW0;
                a2 = 1.0 - alpha;
                break;

            case BiquadType.HighPass:
                b0 = (1.0 + cosW0) / 2.0;
                b1 = -(1.0 + cosW0);
                b2 = b0;
                a0 = 1.0 + alpha;
                a1 = -2.0 * cosW0;
                a2 = 1.0 - alpha;
                break;

            case BiquadType.Peaking:
                b0 = 1.0 + alpha * A;
                b1 = -2.0 * cosW0;
                b2 = 1.0 - alpha * A;
                a0 = 1.0 + alpha / A;
                a1 = -2.0 * cosW0;
                a2 = 1.0 - alpha / A;
                break;

            case BiquadType.LowShelf:
                {
                    double sqrtA2 = 2.0 * Math.Sqrt(A) * alpha;
                    b0 = A * ((A + 1) - (A - 1) * cosW0 + sqrtA2);
                    b1 = 2 * A * ((A - 1) - (A + 1) * cosW0);
                    b2 = A * ((A + 1) - (A - 1) * cosW0 - sqrtA2);
                    a0 = (A + 1) + (A - 1) * cosW0 + sqrtA2;
                    a1 = -2 * ((A - 1) + (A + 1) * cosW0);
                    a2 = (A + 1) + (A - 1) * cosW0 - sqrtA2;
                    break;
                }

            case BiquadType.HighShelf:
                {
                    double sqrtA2 = 2.0 * Math.Sqrt(A) * alpha;
                    b0 = A * ((A + 1) + (A - 1) * cosW0 + sqrtA2);
                    b1 = -2 * A * ((A - 1) + (A + 1) * cosW0);
                    b2 = A * ((A + 1) + (A - 1) * cosW0 - sqrtA2);
                    a0 = (A + 1) - (A - 1) * cosW0 + sqrtA2;
                    a1 = 2 * ((A - 1) - (A + 1) * cosW0);
                    a2 = (A + 1) - (A - 1) * cosW0 - sqrtA2;
                    break;
                }
        }

        _b0 = b0 / a0;
        _b1 = b1 / a0;
        _b2 = b2 / a0;
        _a1 = a1 / a0;
        _a2 = a2 / a0;
        _a0 = 1.0;
    }

    public void Process(ref float l, ref float r)
    {
        double outL = _b0 * l + _z1L;
        _z1L = _b1 * l - _a1 * outL + _z2L;
        _z2L = _b2 * l - _a2 * outL;
        l = (float)outL;

        double outR = _b0 * r + _z1R;
        _z1R = _b1 * r - _a1 * outR + _z2R;
        _z2R = _b2 * r - _a2 * outR;
        r = (float)outR;
    }

    public double GetMagnitudeDb(double freq, double sampleRate)
    {
        double w = 2.0 * Math.PI * freq / sampleRate;
        double cosW = Math.Cos(w);
        double cos2W = Math.Cos(2 * w);
        double sinW = Math.Sin(w);
        double sin2W = Math.Sin(2 * w);

        double numRe = _b0 + _b1 * cosW + _b2 * cos2W;
        double numIm = -(_b1 * sinW + _b2 * sin2W);
        double denRe = _a0 + _a1 * cosW + _a2 * cos2W;
        double denIm = -(_a1 * sinW + _a2 * sin2W);

        double magSq = (numRe * numRe + numIm * numIm) / Math.Max(1e-12, denRe * denRe + denIm * denIm);
        return 10.0 * Math.Log10(Math.Max(1e-8, magSq));
    }
}

public sealed class DelayBuffer
{
    private readonly float[] _buf;
    private int _writeIdx;

    public DelayBuffer(int maxSamples)
    {
        _buf = new float[maxSamples];
    }

    public float ReadInterpolated(double delaySamples)
    {
        double d = Math.Clamp(delaySamples, 1.0, _buf.Length - 2);
        double readPos = _writeIdx - d;
        while (readPos < 0) readPos += _buf.Length;
        int i0 = (int)readPos % _buf.Length;
        int i1 = (i0 + 1) % _buf.Length;
        float frac = (float)(readPos - Math.Floor(readPos));
        return _buf[i0] * (1f - frac) + _buf[i1] * frac;
    }

    public void Write(float sample)
    {
        _buf[_writeIdx] = sample;
        _writeIdx = (_writeIdx + 1) % _buf.Length;
    }
}

public sealed class AlgorithmicStereoReverb
{
    private readonly DelayBuffer[] _combL;
    private readonly DelayBuffer[] _combR;
    private readonly float[] _dampL = new float[4];
    private readonly float[] _dampR = new float[4];
    private readonly DelayBuffer[] _apL;
    private readonly DelayBuffer[] _apR;

    private static readonly int[] CombLensL = { 1557, 1617, 1491, 1422 };
    private static readonly int[] CombLensR = { 1580, 1640, 1514, 1445 };
    private static readonly int[] ApLensL = { 225, 556 };
    private static readonly int[] ApLensR = { 248, 579 };

    public AlgorithmicStereoReverb()
    {
        _combL = CombLensL.Select(n => new DelayBuffer(n + 8)).ToArray();
        _combR = CombLensR.Select(n => new DelayBuffer(n + 8)).ToArray();
        _apL = ApLensL.Select(n => new DelayBuffer(n + 8)).ToArray();
        _apR = ApLensR.Select(n => new DelayBuffer(n + 8)).ToArray();
    }

    public void Process(float inL, float inR, float roomSize, float damp, out float outL, out float outR)
    {
        float input = (inL + inR) * 0.18f;
        float accL = 0, accR = 0;

        for (int i = 0; i < 4; i++)
        {
            float cL = _combL[i].ReadInterpolated(CombLensL[i]);
            _dampL[i] = cL * (1f - damp) + _dampL[i] * damp;
            _combL[i].Write(input + _dampL[i] * roomSize);
            accL += cL;

            float cR = _combR[i].ReadInterpolated(CombLensR[i]);
            _dampR[i] = cR * (1f - damp) + _dampR[i] * damp;
            _combR[i].Write(input + _dampR[i] * roomSize);
            accR += cR;
        }

        for (int i = 0; i < 2; i++)
        {
            float bufL = _apL[i].ReadInterpolated(ApLensL[i]);
            float vL = accL + bufL * 0.5f;
            _apL[i].Write(vL);
            accL = bufL - vL * 0.5f;

            float bufR = _apR[i].ReadInterpolated(ApLensR[i]);
            float vR = accR + bufR * 0.5f;
            _apR[i].Write(vR);
            accR = bufR - vR * 0.5f;
        }

        outL = accL * 0.5f;
        outR = accR * 0.5f;
    }
}

public static class FastFft
{
    public static float[] ComputeMagnitudes(float[] timeDomain, int n)
    {
        double[] re = new double[n];
        double[] im = new double[n];
        for (int i = 0; i < n; i++)
        {
            double win = 0.5 * (1.0 - Math.Cos(2.0 * Math.PI * i / (n - 1)));
            re[i] = timeDomain[i] * win;
        }

        int j = 0;
        for (int i = 1; i < n; i++)
        {
            int bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1) j ^= bit;
            j ^= bit;
            if (i < j) { (re[i], re[j]) = (re[j], re[i]); (im[i], im[j]) = (im[j], im[i]); }
        }

        for (int len = 2; len <= n; len <<= 1)
        {
            double ang = -2.0 * Math.PI / len;
            double wlenRe = Math.Cos(ang), wlenIm = Math.Sin(ang);
            for (int i = 0; i < n; i += len)
            {
                double wRe = 1, wIm = 0;
                for (int k = 0; k < len / 2; k++)
                {
                    int u = i + k, v = i + k + len / 2;
                    double tRe = re[v] * wRe - im[v] * wIm;
                    double tIm = re[v] * wIm + im[v] * wRe;
                    re[v] = re[u] - tRe; im[v] = im[u] - tIm;
                    re[u] += tRe; im[u] += tIm;
                    double nextRe = wRe * wlenRe - wIm * wlenIm;
                    wIm = wRe * wlenIm + wIm * wlenRe;
                    wRe = nextRe;
                }
            }
        }

        float[] mag = new float[n / 2];
        for (int i = 0; i < n / 2; i++)
            mag[i] = (float)(Math.Sqrt(re[i] * re[i] + im[i] * im[i]) / (n * 0.25));
        return mag;
    }
}