using Silk.NET.OpenGL;

namespace ComixRecomp.Runtime.Video;

/// <summary>Minimal 8x8 bitmap-font HUD renderer for FPS/mode badges, toasts, and pause menu.</summary>
public sealed unsafe class HudOverlay : IDisposable
{
    private readonly GL _gl;
    private readonly uint _prog;
    private readonly uint _fontTex;
    private readonly uint _vao;
    private readonly uint _vbo;
    private float[] _verts = new float[4096];
    private int _floatCount;
    private readonly int _uScreenSize, _uUseTex, _uFontTex;

    // Compact 8x8 ASCII glyph bitmap (chars 32..95, 8 bytes per glyph)
    private static readonly byte[] FontAtlas = BuildFontAtlas();

    public HudOverlay(GL gl)
    {
        _gl = gl;

        uint vs = Compile(ShaderType.VertexShader, GlRenderer.LoadShader("hud.vert.glsl"));
        uint fs = Compile(ShaderType.FragmentShader, GlRenderer.LoadShader("hud.frag.glsl"));
        _prog = _gl.CreateProgram();
        _gl.AttachShader(_prog, vs);
        _gl.AttachShader(_prog, fs);
        _gl.LinkProgram(_prog);
        _gl.DeleteShader(vs);
        _gl.DeleteShader(fs);

        _fontTex = _gl.GenTexture();
        _gl.BindTexture(TextureTarget.Texture2D, _fontTex);
        fixed (byte* p = FontAtlas)
        {
            _gl.TexImage2D(TextureTarget.Texture2D, 0, InternalFormat.R8, 512, 8, 0,
                PixelFormat.Red, PixelType.UnsignedByte, p);
        }
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Nearest);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Nearest);

        _vao = _gl.GenVertexArray();
        _vbo = _gl.GenBuffer();
        _gl.BindVertexArray(_vao);
        _gl.BindBuffer(BufferTargetARB.ArrayBuffer, _vbo);
        uint stride = 8 * sizeof(float);
        _gl.EnableVertexAttribArray(0);
        _gl.VertexAttribPointer(0, 2, VertexAttribPointerType.Float, false, stride, (void*)0);
        _gl.EnableVertexAttribArray(1);
        _gl.VertexAttribPointer(1, 2, VertexAttribPointerType.Float, false, stride, (void*)(2 * sizeof(float)));
        _gl.EnableVertexAttribArray(2);
        _gl.VertexAttribPointer(2, 4, VertexAttribPointerType.Float, false, stride, (void*)(4 * sizeof(float)));

        _uScreenSize = _gl.GetUniformLocation(_prog, "uScreenSize");
        _uUseTex = _gl.GetUniformLocation(_prog, "uUseTex");
        _uFontTex = _gl.GetUniformLocation(_prog, "uFontTex");
    }

    private uint Compile(ShaderType type, string src)
    {
        uint s = _gl.CreateShader(type);
        _gl.ShaderSource(s, src);
        _gl.CompileShader(s);
        return s;
    }

    public void Begin() => _floatCount = 0;

    public void DrawRect(float x, float y, float w, float h, float r, float g, float b, float a)
        => AddQuad(x, y, w, h, 0, 0, 0, 0, r, g, b, a);

    public void DrawTri(float x0, float y0, float x1, float y1, float x2, float y2,
        float r, float g, float b, float a)
    {
        PushVert(x0, y0, 0, 0, r, g, b, a);
        PushVert(x1, y1, 0, 0, r, g, b, a);
        PushVert(x2, y2, 0, 0, r, g, b, a);
    }

    public void DrawText(string text, float x, float y, float scale, float r, float g, float b, float a)
    {
        float cw = 8 * scale;
        float ch = 8 * scale;
        for (int i = 0; i < text.Length; i++)
        {
            char c = char.ToUpperInvariant(text[i]);
            if (c < 32 || c > 95) c = ' ';
            int idx = c - 32;
            float u0 = (idx * 8) / 512f;
            float u1 = ((idx + 1) * 8) / 512f;
            AddQuad(x + i * cw, y, cw, ch, u0, 0f, u1, 1f, r, g, b, a);
        }
    }

    public void End(int winW, int winH, bool textPass)
    {
        if (_floatCount == 0) return;
        _gl.Enable(EnableCap.Blend);
        _gl.BlendFunc(BlendingFactor.SrcAlpha, BlendingFactor.OneMinusSrcAlpha);
        _gl.UseProgram(_prog);
        _gl.Uniform2(_uScreenSize, (float)winW, (float)winH);
        _gl.Uniform1(_uUseTex, textPass ? 1 : 0);
        _gl.ActiveTexture(TextureUnit.Texture0);
        _gl.BindTexture(TextureTarget.Texture2D, _fontTex);
        _gl.Uniform1(_uFontTex, 0);

        _gl.BindVertexArray(_vao);
        _gl.BindBuffer(BufferTargetARB.ArrayBuffer, _vbo);
        fixed (float* p = _verts)
            _gl.BufferData(BufferTargetARB.ArrayBuffer, (nuint)(_floatCount * sizeof(float)), p, BufferUsageARB.StreamDraw);
        _gl.DrawArrays(PrimitiveType.Triangles, 0, (uint)(_floatCount / 8));
        _gl.Disable(EnableCap.Blend);
        _floatCount = 0;
    }

    private void AddQuad(float x, float y, float w, float h, float u0, float v0, float u1, float v1,
        float r, float g, float b, float a)
    {
        PushVert(x, y, u0, v0, r, g, b, a);
        PushVert(x + w, y, u1, v0, r, g, b, a);
        PushVert(x + w, y + h, u1, v1, r, g, b, a);
        PushVert(x, y, u0, v0, r, g, b, a);
        PushVert(x + w, y + h, u1, v1, r, g, b, a);
        PushVert(x, y + h, u0, v1, r, g, b, a);
    }

    private void PushVert(float x, float y, float u, float v, float r, float g, float b, float a)
    {
        if (_floatCount + 8 > _verts.Length)
            Array.Resize(ref _verts, _verts.Length * 2);
        _verts[_floatCount++] = x; _verts[_floatCount++] = y; _verts[_floatCount++] = u; _verts[_floatCount++] = v;
        _verts[_floatCount++] = r; _verts[_floatCount++] = g; _verts[_floatCount++] = b; _verts[_floatCount++] = a;
    }

    private static byte[] BuildFontAtlas()
    {
        // Minimal 5x7 glyphs inside 8x8 cells for 64 ASCII characters (32..95)
        var atlas = new byte[512 * 8];
        void SetGlyph(char ch, params string[] rows)
        {
            int idx = ch - 32;
            if (idx < 0 || idx >= 64) return;
            for (int y = 0; y < Math.Min(7, rows.Length); y++)
                for (int x = 0; x < Math.Min(6, rows[y].Length); x++)
                    if (rows[y][x] == '#')
                        atlas[y * 512 + idx * 8 + x] = 255;
        }

        SetGlyph(' ', "     ");
        SetGlyph('!', "  #  ", "  #  ", "  #  ", "  #  ", "  #  ", "     ", "  #  ");
        SetGlyph('-', "     ", "     ", "     ", "#####", "     ", "     ", "     ");
        SetGlyph('.', "     ", "     ", "     ", "     ", "     ", "     ", "  #  ");
        SetGlyph(':', "     ", "  #  ", "     ", "     ", "     ", "  #  ", "     ");
        SetGlyph('/', "    #", "   # ", "   # ", "  #  ", " #   ", " #   ", "#    ");
        SetGlyph('(', "   # ", "  #  ", " #   ", " #   ", " #   ", "  #  ", "   # ");
        SetGlyph(')', " #   ", "  #  ", "   # ", "   # ", "   # ", "  #  ", " #   ");
        SetGlyph('+', "     ", "  #  ", "  #  ", "#####", "  #  ", "  #  ", "     ");
        SetGlyph('0', " ### ", "#   #", "#  ##", "# # #", "##  #", "#   #", " ### ");
        SetGlyph('1', "  #  ", " ##  ", "  #  ", "  #  ", "  #  ", "  #  ", " ### ");
        SetGlyph('2', " ### ", "#   #", "    #", "  ## ", " #   ", "#    ", "#####");
        SetGlyph('3', " ### ", "#   #", "    #", "  ## ", "    #", "#   #", " ### ");
        SetGlyph('4', "   # ", "  ## ", " # # ", "#  # ", "#####", "   # ", "   # ");
        SetGlyph('5', "#####", "#    ", "#### ", "    #", "    #", "#   #", " ### ");
        SetGlyph('6', " ### ", "#    ", "#### ", "#   #", "#   #", "#   #", " ### ");
        SetGlyph('7', "#####", "    #", "   # ", "  #  ", " #   ", " #   ", " #   ");
        SetGlyph('8', " ### ", "#   #", "#   #", " ### ", "#   #", "#   #", " ### ");
        SetGlyph('9', " ### ", "#   #", "#   #", " ####", "    #", "   # ", " ### ");
        SetGlyph('A', " ### ", "#   #", "#   #", "#####", "#   #", "#   #", "#   #");
        SetGlyph('B', "#### ", "#   #", "#   #", "#### ", "#   #", "#   #", "#### ");
        SetGlyph('C', " ####", "#    ", "#    ", "#    ", "#    ", "#    ", " ####");
        SetGlyph('D', "#### ", "#   #", "#   #", "#   #", "#   #", "#   #", "#### ");
        SetGlyph('E', "#####", "#    ", "#    ", "#### ", "#    ", "#    ", "#####");
        SetGlyph('F', "#####", "#    ", "#    ", "#### ", "#    ", "#    ", "#    ");
        SetGlyph('G', " ####", "#    ", "#    ", "# ###", "#   #", "#   #", " ####");
        SetGlyph('H', "#   #", "#   #", "#   #", "#####", "#   #", "#   #", "#   #");
        SetGlyph('I', " ### ", "  #  ", "  #  ", "  #  ", "  #  ", "  #  ", " ### ");
        SetGlyph('J', "  ###", "   # ", "   # ", "   # ", "#  # ", "#  # ", " ##  ");
        SetGlyph('K', "#   #", "#  # ", "# #  ", "##   ", "# #  ", "#  # ", "#   #");
        SetGlyph('L', "#    ", "#    ", "#    ", "#    ", "#    ", "#    ", "#####");
        SetGlyph('M', "#   #", "## ##", "# # #", "#   #", "#   #", "#   #", "#   #");
        SetGlyph('N', "#   #", "##  #", "# # #", "#  ##", "#   #", "#   #", "#   #");
        SetGlyph('O', " ### ", "#   #", "#   #", "#   #", "#   #", "#   #", " ### ");
        SetGlyph('P', "#### ", "#   #", "#   #", "#### ", "#    ", "#    ", "#    ");
        SetGlyph('Q', " ### ", "#   #", "#   #", "#   #", "# # #", "#  # ", " ## #");
        SetGlyph('R', "#### ", "#   #", "#   #", "#### ", "# #  ", "#  # ", "#   #");
        SetGlyph('S', " ####", "#    ", "#    ", " ### ", "    #", "    #", "#### ");
        SetGlyph('T', "#####", "  #  ", "  #  ", "  #  ", "  #  ", "  #  ", "  #  ");
        SetGlyph('U', "#   #", "#   #", "#   #", "#   #", "#   #", "#   #", " ### ");
        SetGlyph('V', "#   #", "#   #", "#   #", "#   #", " # # ", " # # ", "  #  ");
        SetGlyph('W', "#   #", "#   #", "#   #", "# # #", "# # #", "## ##", "#   #");
        SetGlyph('X', "#   #", "#   #", " # # ", "  #  ", " # # ", "#   #", "#   #");
        SetGlyph('Y', "#   #", "#   #", " # # ", "  #  ", "  #  ", "  #  ", "  #  ");
        SetGlyph('Z', "#####", "    #", "   # ", "  #  ", " #   ", "#    ", "#####");
        return atlas;
    }

    public void Dispose()
    {
        _gl.DeleteProgram(_prog);
        _gl.DeleteTexture(_fontTex);
        _gl.DeleteBuffer(_vbo);
        _gl.DeleteVertexArray(_vao);
    }
}
