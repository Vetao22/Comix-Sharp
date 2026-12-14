using Silk.NET.OpenGL;

namespace ComixRecomp.Runtime.Video;

/// <summary>
/// Preallocated 256-particle OpenGL renderer adding crisp high-resolution sparks and inked comic smoke puffs
/// synced strictly to genuine gameplay flash bursts (excluding HUD sprites).
/// </summary>
public sealed unsafe class ParticleSystem : IDisposable
{
    private const int MaxParticles = 256;
    private const int FloatsPerVertex = 9; // x, y, u, v, r, g, b, a, shape
    private const int VerticesPerQuad = 6;

    private struct Particle
    {
        public bool Active;
        public float X, Y;       // normalized [0..1] inside game viewport
        public float Vx, Vy;
        public float Size;       // radius in viewport height units
        public float Angle, VAngle;
        public float Life, MaxLife;
        public float R, G, B, A;
        public int Shape;        // 0=Spark, 1=Smoke, 2=Paper
    }

    private readonly GL _gl;
    private readonly uint _prog;
    private readonly uint _vao;
    private readonly uint _vbo;
    private readonly int _uScreenSize;

    private readonly Particle[] _pool = new Particle[MaxParticles];
    private readonly float[] _verts = new float[MaxParticles * VerticesPerQuad * FloatsPerVertex];
    private int _nextSlot;
    private int _floatCount;
    private uint _rng = 0x9E3779B9u;
    private int _flashCooldown;

    public int ActiveCount
    {
        get
        {
            int count = 0;
            for (int i = 0; i < MaxParticles; i++)
                if (_pool[i].Active) count++;
            return count;
        }
    }

    public ParticleSystem(GL gl)
    {
        _gl = gl;
        uint vs = Compile(ShaderType.VertexShader, GlRenderer.LoadShader("particle.vert.glsl"));
        uint fs = Compile(ShaderType.FragmentShader, GlRenderer.LoadShader("particle.frag.glsl"));
        _prog = _gl.CreateProgram();
        _gl.AttachShader(_prog, vs);
        _gl.AttachShader(_prog, fs);
        _gl.LinkProgram(_prog);
        _gl.DeleteShader(vs);
        _gl.DeleteShader(fs);

        _uScreenSize = _gl.GetUniformLocation(_prog, "uScreenSize");

        _vao = _gl.GenVertexArray();
        _vbo = _gl.GenBuffer();
        _gl.BindVertexArray(_vao);
        _gl.BindBuffer(BufferTargetARB.ArrayBuffer, _vbo);
        uint stride = FloatsPerVertex * sizeof(float);
        _gl.EnableVertexAttribArray(0);
        _gl.VertexAttribPointer(0, 2, VertexAttribPointerType.Float, false, stride, (void*)0);
        _gl.EnableVertexAttribArray(1);
        _gl.VertexAttribPointer(1, 2, VertexAttribPointerType.Float, false, stride, (void*)(2 * sizeof(float)));
        _gl.EnableVertexAttribArray(2);
        _gl.VertexAttribPointer(2, 4, VertexAttribPointerType.Float, false, stride, (void*)(4 * sizeof(float)));
        _gl.EnableVertexAttribArray(3);
        _gl.VertexAttribPointer(3, 1, VertexAttribPointerType.Float, false, stride, (void*)(8 * sizeof(float)));
    }

    public void Clear()
    {
        for (int i = 0; i < MaxParticles; i++) _pool[i].Active = false;
    }

    public void SampleGameplayEvents(
        uint[] prevFb, uint[] currFb, byte[] layerMap, int srcW, int srcH, bool inGameplay)
    {
        if (!inGameplay) return;

        if (_flashCooldown > 0)
        {
            _flashCooldown--;
            return;
        }

        int total = srcW * srcH;
        if (prevFb.Length < total || currFb.Length < total || layerMap.Length < total)
            return;

        // Temporal flash-burst detector: ignores moving persistent sprites (e.g. Sketch's hair/shirt)
        // by rejecting neutral white and checking that bright saturated color wasn't nearby in prevFb.
        int flashCount = 0;
        float sumX = 0f, sumY = 0f, sumR = 0f, sumG = 0f, sumB = 0f;
        int yMax = Math.Min(srcH - 14, 212);

        for (int y = 46; y < yMax; y += 6)
        {
            int row = y * srcW;
            for (int x = 14; x < srcW - 14; x += 6)
            {
                int idx = row + x;
                if (layerMap[idx] < 240) continue; // Gameplay sprites only (excludes HUD at 192)

                uint c = currFb[idx];
                int r = (int)(c & 0xFF);
                int g = (int)((c >> 8) & 0xFF);
                int b = (int)((c >> 16) & 0xFF);
                int curLum = (r * 30 + g * 59 + b * 11) / 100;
                if (curLum <= 200) continue;

                int mx = Math.Max(r, Math.Max(g, b));
                int mn = Math.Min(r, Math.Min(g, b));
                int curSat = mx - mn;
                if (curSat <= 120) continue; // Reject neutral whites (shirt, speech bubbles, chalk)

                uint p = prevFb[idx];
                int pr = (int)(p & 0xFF);
                int pg = (int)((p >> 8) & 0xFF);
                int pb = (int)((p >> 16) & 0xFF);
                int prevLum = (pr * 30 + pg * 59 + pb * 11) / 100;
                if (curLum - prevLum <= 115) continue;

                // Reject sprite translation: skip if similar bright saturated sprite pixel was within +-12px last frame
                if (HasNearbyBrightSat(prevFb, srcW, srcH, x, y)) continue;

                flashCount++;
                sumX += x;
                sumY += y;
                sumR += r;
                sumG += g;
                sumB += b;
            }
        }

        if (flashCount >= 7)
        {
            _flashCooldown = 4;
            float avgX = (sumX / flashCount) / srcW;
            float avgY = (sumY / flashCount) / srcH;
            float avgR = sumR / flashCount;
            float avgB = sumB / flashCount;

            bool warm = avgR > avgB + 35f;
            float sr = warm ? 1.0f : 0.35f;
            float sg = warm ? 0.78f : 0.88f;
            float sb = warm ? 0.22f : 1.0f;

            int sparkCount = Math.Min(6, Math.Max(3, flashCount / 2));
            for (int i = 0; i < sparkCount; i++)
                SpawnSpark(avgX + RandRange(-0.025f, 0.025f), avgY + RandRange(-0.025f, 0.025f), sr, sg, sb);

            if (flashCount >= 14)
            {
                int smokeCount = flashCount >= 22 ? 3 : 2;
                for (int i = 0; i < smokeCount; i++)
                    SpawnSmoke(avgX + RandRange(-0.03f, 0.03f), avgY + RandRange(-0.02f, 0.02f));
            }
        }
    }

    private static bool HasNearbyBrightSat(uint[] fb, int w, int h, int cx, int cy)
    {
        for (int dy = -12; dy <= 12; dy += 6)
        {
            int sy = cy + dy;
            if ((uint)sy >= (uint)h) continue;
            int row = sy * w;
            for (int dx = -12; dx <= 12; dx += 6)
            {
                int sx = cx + dx;
                if ((uint)sx >= (uint)w) continue;
                uint c = fb[row + sx];
                int r = (int)(c & 0xFF);
                int g = (int)((c >> 8) & 0xFF);
                int b = (int)((c >> 16) & 0xFF);
                int lum = (r * 30 + g * 59 + b * 11) / 100;
                int sat = Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b));
                if (lum > 185 && sat > 100)
                    return true;
            }
        }
        return false;
    }

    public void Update(float dt)
    {
        if (dt <= 0) return;
        for (int i = 0; i < MaxParticles; i++)
        {
            ref var p = ref _pool[i];
            if (!p.Active) continue;

            p.Life -= dt;
            if (p.Life <= 0f)
            {
                p.Active = false;
                continue;
            }

            p.X += p.Vx * dt;
            p.Y += p.Vy * dt;
            p.Angle += p.VAngle * dt;

            if (p.Shape == 0)
                p.Vy += 0.45f * dt;
            else if (p.Shape == 1)
                p.Size += 0.015f * dt;
        }
    }

    public void Render(int winW, int winH, int vpX, int vpY, int vpW, int vpH)
    {
        if (winW <= 0 || winH <= 0 || vpW <= 0 || vpH <= 0) return;

        float topY = winH - (vpY + vpH);

        _gl.UseProgram(_prog);
        _gl.Uniform2(_uScreenSize, (float)winW, (float)winH);
        _gl.BindVertexArray(_vao);
        _gl.BindBuffer(BufferTargetARB.ArrayBuffer, _vbo);
        _gl.Enable(EnableCap.Blend);

        _floatCount = 0;
        for (int i = 0; i < MaxParticles; i++)
        {
            ref readonly var p = ref _pool[i];
            if (!p.Active || p.Shape == 0) continue;
            EmitQuad(in p, vpX, topY, vpW, vpH);
        }
        if (_floatCount > 0)
        {
            _gl.BlendFunc(BlendingFactor.SrcAlpha, BlendingFactor.OneMinusSrcAlpha);
            Flush();
        }

        _floatCount = 0;
        for (int i = 0; i < MaxParticles; i++)
        {
            ref readonly var p = ref _pool[i];
            if (!p.Active || p.Shape != 0) continue;
            EmitQuad(in p, vpX, topY, vpW, vpH);
        }
        if (_floatCount > 0)
        {
            _gl.BlendFunc(BlendingFactor.SrcAlpha, BlendingFactor.One);
            Flush();
        }

        _gl.Disable(EnableCap.Blend);
    }

    private void Flush()
    {
        fixed (float* ptr = _verts)
            _gl.BufferData(BufferTargetARB.ArrayBuffer, (nuint)(_floatCount * sizeof(float)), ptr, BufferUsageARB.StreamDraw);
        _gl.DrawArrays(PrimitiveType.Triangles, 0, (uint)(_floatCount / FloatsPerVertex));
        _floatCount = 0;
    }

    private void EmitQuad(in Particle p, float vpX, float vpTopY, float vpW, float vpH)
    {
        if (_floatCount + VerticesPerQuad * FloatsPerVertex > _verts.Length) return;

        float lifeNorm = Math.Clamp(p.Life / Math.Max(0.01f, p.MaxLife), 0f, 1f);
        float alpha = p.A * (p.Shape == 1 ? MathF.Sin(lifeNorm * MathF.PI) : lifeNorm);
        float cx = vpX + p.X * vpW;
        float cy = vpTopY + p.Y * vpH;
        float rad = p.Size * vpH;
        float rx = p.Shape == 0 ? rad * 1.8f : rad;
        float ry = p.Shape == 0 ? rad * 0.65f : rad;

        float cos = MathF.Cos(p.Angle);
        float sin = MathF.Sin(p.Angle);

        float x0 = -rx, y0 = -ry;
        float x1 = rx, y1 = -ry;
        float x2 = rx, y2 = ry;
        float x3 = -rx, y3 = ry;

        float px0 = cx + x0 * cos - y0 * sin, py0 = cy + x0 * sin + y0 * cos;
        float px1 = cx + x1 * cos - y1 * sin, py1 = cy + x1 * sin + y1 * cos;
        float px2 = cx + x2 * cos - y2 * sin, py2 = cy + x2 * sin + y2 * cos;
        float px3 = cx + x3 * cos - y3 * sin, py3 = cy + x3 * sin + y3 * cos;

        Push(px0, py0, 0f, 0f, p.R, p.G, p.B, alpha, p.Shape);
        Push(px1, py1, 1f, 0f, p.R, p.G, p.B, alpha, p.Shape);
        Push(px2, py2, 1f, 1f, p.R, p.G, p.B, alpha, p.Shape);
        Push(px0, py0, 0f, 0f, p.R, p.G, p.B, alpha, p.Shape);
        Push(px2, py2, 1f, 1f, p.R, p.G, p.B, alpha, p.Shape);
        Push(px3, py3, 0f, 1f, p.R, p.G, p.B, alpha, p.Shape);
    }

    private void Push(float x, float y, float u, float v, float r, float g, float b, float a, float shape)
    {
        _verts[_floatCount++] = x; _verts[_floatCount++] = y;
        _verts[_floatCount++] = u; _verts[_floatCount++] = v;
        _verts[_floatCount++] = r; _verts[_floatCount++] = g; _verts[_floatCount++] = b; _verts[_floatCount++] = a;
        _verts[_floatCount++] = shape;
    }

    private void SpawnSpark(float x, float y, float r, float g, float b)
    {
        float vx = RandRange(-0.26f, 0.26f);
        float vy = RandRange(-0.34f, 0.08f);
        Alloc(new Particle
        {
            Active = true, X = x, Y = y, Vx = vx, Vy = vy,
            Size = RandRange(0.012f, 0.022f),
            Angle = MathF.Atan2(vy, vx), VAngle = 0f,
            Life = 0.35f, MaxLife = 0.35f,
            R = r, G = g, B = b, A = 0.92f, Shape = 0,
        });
    }

    private void SpawnSmoke(float x, float y)
    {
        float g = RandRange(0.72f, 0.88f);
        Alloc(new Particle
        {
            Active = true, X = x, Y = y,
            Vx = RandRange(-0.05f, 0.05f), Vy = RandRange(-0.14f, -0.04f),
            Size = RandRange(0.018f, 0.032f),
            Angle = RandRange(0f, 6.28f), VAngle = RandRange(-1.5f, 1.5f),
            Life = 0.65f, MaxLife = 0.65f,
            R = g, G = g, B = g + 0.03f, A = 0.55f, Shape = 1,
        });
    }

    private void Alloc(in Particle p)
    {
        _pool[_nextSlot] = p;
        _nextSlot = (_nextSlot + 1) % MaxParticles;
    }

    private uint NextRand()
    {
        uint x = _rng;
        x ^= x << 13;
        x ^= x >> 17;
        x ^= x << 5;
        _rng = x;
        return x;
    }

    private float RandRange(float min, float max)
        => min + (NextRand() / (float)uint.MaxValue) * (max - min);

    private uint Compile(ShaderType type, string src)
    {
        uint s = _gl.CreateShader(type);
        _gl.ShaderSource(s, src);
        _gl.CompileShader(s);
        _gl.GetShader(s, ShaderParameterName.CompileStatus, out int status);
        if (status == 0)
            throw new InvalidOperationException($"Particle shader compile error ({type}): {_gl.GetShaderInfoLog(s)}");
        return s;
    }

    public void Dispose()
    {
        _gl.DeleteProgram(_prog);
        _gl.DeleteBuffer(_vbo);
        _gl.DeleteVertexArray(_vao);
    }
}
