using System.Reflection;
using ComixRecomp.Core.Config;
using ComixRecomp.Core.TexturePack;
using ComixRecomp.Core.Video;
using Silk.NET.OpenGL;

namespace ComixRecomp.Runtime.Video;

/// <summary>
/// Multi-pass OpenGL 3.3 pipeline with cached uniforms, single-texture swap uploads, VDP semantic
/// layer mask (preserving the original HUD), adaptive vector ink outline, selective bloom, and AA.
/// </summary>
public sealed unsafe class GlRenderer : IDisposable
{
    private readonly GL _gl;
    private readonly uint _emptyVao;

    private uint _prevTex;
    private uint _currTex;
    private uint _layerTex;
    private uint _hdLookupTex;
    private uint _hdAtlasTex;
    private uint _interpFbo, _interpTex;
    private uint _upscaleFbo, _upscaleTex;
    private uint _bloomFboA, _bloomTexA;
    private uint _bloomFboB, _bloomTexB;
    private int _srcW, _upscaleW, _upscaleH, _bloomW, _bloomH;

    private readonly uint _interpProg;
    private readonly uint _upscaleProg;
    private readonly uint _bloomExtractProg;
    private readonly uint _bloomBlurProg;
    private readonly uint _aaProg;

    private readonly int _uInterpPrev, _uInterpCurr, _uInterpLayer, _uInterpAlpha, _uInterpEnabled, _uInterpSize;
    private readonly int _uUpSrc, _uUpHdLookup, _uUpHdAtlas, _uUpSrcSize, _uUpDstSize, _uUpFilter, _uUpRemaster, _uUpSat, _uUpInk, _uUpScan;
    private readonly int _uUpVectorInk, _uUpUseHdAssets, _uUpDeDither;
    private readonly int _uBloomExtTex;
    private readonly int _uBlurTex, _uBlurTexel, _uBlurDir;
    private readonly int _uAaTex, _uAaBloomTex, _uAaSize, _uAaMode, _uAaBloomEn;

    public (int x, int y, int w, int h) LastViewport { get; private set; } = (0, 0, 1280, 720);

    public GlRenderer(GL gl, int srcWidth, int renderScale)
    {
        _gl = gl;
        _emptyVao = _gl.GenVertexArray();

        _interpProg = LinkProgram("fullscreen.vert.glsl", "interpolate.frag.glsl");
        _upscaleProg = LinkProgram("fullscreen.vert.glsl", "upscale_remaster.frag.glsl");
        _bloomExtractProg = LinkProgram("fullscreen.vert.glsl", "bloom_extract.frag.glsl");
        _bloomBlurProg = LinkProgram("fullscreen.vert.glsl", "bloom_blur.frag.glsl");
        _aaProg = LinkProgram("fullscreen.vert.glsl", "aa_present.frag.glsl");

        _uInterpPrev = _gl.GetUniformLocation(_interpProg, "uPrevTex");
        _uInterpCurr = _gl.GetUniformLocation(_interpProg, "uCurrTex");
        _uInterpLayer = _gl.GetUniformLocation(_interpProg, "uLayerTex");
        _uInterpAlpha = _gl.GetUniformLocation(_interpProg, "uAlpha");
        _uInterpEnabled = _gl.GetUniformLocation(_interpProg, "uEnabled");
        _uInterpSize = _gl.GetUniformLocation(_interpProg, "uTexSize");

        _uUpSrc = _gl.GetUniformLocation(_upscaleProg, "uSourceTex");
        _uUpHdLookup = _gl.GetUniformLocation(_upscaleProg, "uHdLookupTex");
        _uUpHdAtlas = _gl.GetUniformLocation(_upscaleProg, "uHdAtlasTex");
        _uUpSrcSize = _gl.GetUniformLocation(_upscaleProg, "uSrcSize");
        _uUpDstSize = _gl.GetUniformLocation(_upscaleProg, "uDstSize");
        _uUpFilter = _gl.GetUniformLocation(_upscaleProg, "uFilter");
        _uUpRemaster = _gl.GetUniformLocation(_upscaleProg, "uRemaster");
        _uUpSat = _gl.GetUniformLocation(_upscaleProg, "uSaturation");
        _uUpInk = _gl.GetUniformLocation(_upscaleProg, "uInkStrength");
        _uUpScan = _gl.GetUniformLocation(_upscaleProg, "uScanlineIntensity");
        _uUpVectorInk = _gl.GetUniformLocation(_upscaleProg, "uVectorInk");
        _uUpUseHdAssets = _gl.GetUniformLocation(_upscaleProg, "uUseTexturePack");
        _uUpDeDither = _gl.GetUniformLocation(_upscaleProg, "uDeDither");

        _uBloomExtTex = _gl.GetUniformLocation(_bloomExtractProg, "uUpscaledTex");
        _uBlurTex = _gl.GetUniformLocation(_bloomBlurProg, "uTex");
        _uBlurTexel = _gl.GetUniformLocation(_bloomBlurProg, "uTexelSize");
        _uBlurDir = _gl.GetUniformLocation(_bloomBlurProg, "uDirection");

        _uAaTex = _gl.GetUniformLocation(_aaProg, "uUpscaledTex");
        _uAaBloomTex = _gl.GetUniformLocation(_aaProg, "uBloomTex");
        _uAaSize = _gl.GetUniformLocation(_aaProg, "uTexSize");
        _uAaMode = _gl.GetUniformLocation(_aaProg, "uAaMode");
        _uAaBloomEn = _gl.GetUniformLocation(_aaProg, "uBloomEnabled");

        _hdAtlasTex = CreateHdAtlasTexture();
        EnsureSourceTargets(srcWidth);
        int initScale = Math.Clamp(renderScale, 1, 8);
        ResizeUpscaleTarget(_srcW * initScale, Vdp.ScreenHeight * initScale);
    }

    public void UploadHdAtlasTiles(TexturePackRuntime? runtime, int maxPerFrame = 256)
    {
        if (runtime == null || _hdAtlasTex == 0) return;
        _gl.BindTexture(TextureTarget.Texture2D, _hdAtlasTex);

        if (runtime.NeedsGpuClear)
        {
            const uint atlasPx = TexturePackRuntime.AtlasGridCols * TexturePackRuntime.AtlasTileSize;
            _gl.TexImage2D(TextureTarget.Texture2D, 0, InternalFormat.Rgba8,
                atlasPx, atlasPx, 0, PixelFormat.Rgba, PixelType.UnsignedByte, null);
            runtime.NeedsGpuClear = false;
        }

        int uploaded = 0;
        while (uploaded < maxPerFrame && runtime.TryDequeuePendingUpload(out var item))
        {
            if (item.Slot == 0 || item.Slot > TexturePackRuntime.MaxAtlasSlots) continue;
            int s = item.Slot - 1;
            int col = s & (TexturePackRuntime.AtlasGridCols - 1);
            int row = s / TexturePackRuntime.AtlasGridCols;
            fixed (byte* ptr = item.Rgba32)
            {
                _gl.TexSubImage2D(TextureTarget.Texture2D, 0,
                    col * TexturePackRuntime.AtlasTileSize, row * TexturePackRuntime.AtlasTileSize,
                    TexturePackRuntime.AtlasTileSize, TexturePackRuntime.AtlasTileSize,
                    PixelFormat.Rgba, PixelType.UnsignedByte, ptr);
            }
            uploaded++;
        }
    }

    public void UploadHdLookup(uint[] hdLookup)
    {
        if (_hdLookupTex == 0) return;
        fixed (uint* pHd = hdLookup)
        {
            _gl.BindTexture(TextureTarget.Texture2D, _hdLookupTex);
            _gl.TexSubImage2D(TextureTarget.Texture2D, 0, 0, 0, (uint)_srcW, Vdp.ScreenHeight,
                PixelFormat.RedInteger, PixelType.UnsignedInt, pHd);
        }
    }

    public void ResetFrames(uint[] prevRgba, uint[] currRgba, byte[] layerMap, int srcWidth)
    {
        EnsureSourceTargets(srcWidth);
        fixed (uint* pPrev = prevRgba)
        {
            _gl.BindTexture(TextureTarget.Texture2D, _prevTex);
            _gl.TexSubImage2D(TextureTarget.Texture2D, 0, 0, 0, (uint)_srcW, Vdp.ScreenHeight,
                PixelFormat.Rgba, PixelType.UnsignedByte, pPrev);
        }
        fixed (uint* pCurr = currRgba)
        {
            _gl.BindTexture(TextureTarget.Texture2D, _currTex);
            _gl.TexSubImage2D(TextureTarget.Texture2D, 0, 0, 0, (uint)_srcW, Vdp.ScreenHeight,
                PixelFormat.Rgba, PixelType.UnsignedByte, pCurr);
        }
        UploadLayerMap(layerMap);
    }

    public void UploadFrame(uint[] currRgba, byte[] layerMap, int srcWidth)
    {
        EnsureSourceTargets(srcWidth);
        (_prevTex, _currTex) = (_currTex, _prevTex);
        fixed (uint* pCurr = currRgba)
        {
            _gl.BindTexture(TextureTarget.Texture2D, _currTex);
            _gl.TexSubImage2D(TextureTarget.Texture2D, 0, 0, 0, (uint)_srcW, Vdp.ScreenHeight,
                PixelFormat.Rgba, PixelType.UnsignedByte, pCurr);
        }
        UploadLayerMap(layerMap);
    }

    private void UploadLayerMap(byte[] layerMap)
    {
        _gl.PixelStore(PixelStoreParameter.UnpackAlignment, 1);
        fixed (byte* pLayer = layerMap)
        {
            _gl.BindTexture(TextureTarget.Texture2D, _layerTex);
            _gl.TexSubImage2D(TextureTarget.Texture2D, 0, 0, 0, (uint)_srcW, Vdp.ScreenHeight,
                PixelFormat.Red, PixelType.UnsignedByte, pLayer);
        }
        _gl.PixelStore(PixelStoreParameter.UnpackAlignment, 4);
    }

    public void Render(int winW, int winH, float alpha, GraphicsSettings gfx)
    {
        int scale = Math.Clamp(gfx.RenderScale, 1, 8);
        float targetRatio = gfx.Aspect switch
        {
            AspectMode.Widescreen16x9 => 16f / 9f,
            AspectMode.Widescreen16x10 => 16f / 10f,
            AspectMode.Ultrawide21x9 => 21f / 9f,
            AspectMode.SuperUltrawide32x9 => 32f / 9f,
            AspectMode.Stretch when winH > 0 => Math.Clamp(winW / (float)winH, 0.5f, 4.0f),
            _ => _srcW / (float)Vdp.ScreenHeight,
        };
        int targetUpH = Vdp.ScreenHeight * scale;
        int targetUpW = Math.Clamp((int)Math.Round(targetUpH * targetRatio), _srcW * scale, 4096);
        if (targetUpW != _upscaleW || targetUpH != _upscaleH)
            ResizeUpscaleTarget(targetUpW, targetUpH);

        _gl.BindVertexArray(_emptyVao);
        _gl.Disable(EnableCap.Blend);

        // Pass 1: Temporal High-FPS + Layer mask packing -> _interpFbo
        _gl.BindFramebuffer(FramebufferTarget.Framebuffer, _interpFbo);
        _gl.Viewport(0, 0, (uint)_srcW, Vdp.ScreenHeight);
        _gl.UseProgram(_interpProg);
        _gl.ActiveTexture(TextureUnit.Texture0);
        _gl.BindTexture(TextureTarget.Texture2D, _prevTex);
        _gl.Uniform1(_uInterpPrev, 0);
        _gl.ActiveTexture(TextureUnit.Texture1);
        _gl.BindTexture(TextureTarget.Texture2D, _currTex);
        _gl.Uniform1(_uInterpCurr, 1);
        _gl.ActiveTexture(TextureUnit.Texture2);
        _gl.BindTexture(TextureTarget.Texture2D, _layerTex);
        _gl.Uniform1(_uInterpLayer, 2);
        _gl.Uniform1(_uInterpAlpha, alpha);
        _gl.Uniform1(_uInterpEnabled, gfx.HighFrameRate ? 1 : 0);
        _gl.Uniform2(_uInterpSize, (float)_srcW, (float)Vdp.ScreenHeight);
        _gl.DrawArrays(PrimitiveType.Triangles, 0, 3);

        // Pass 2: Upscale + Texture Pack Atlas + De-Dither + Adaptive Vector Ink -> _upscaleFbo
        _gl.BindFramebuffer(FramebufferTarget.Framebuffer, _upscaleFbo);
        _gl.Viewport(0, 0, (uint)_upscaleW, (uint)_upscaleH);
        _gl.UseProgram(_upscaleProg);
        _gl.ActiveTexture(TextureUnit.Texture0);
        _gl.BindTexture(TextureTarget.Texture2D, _interpTex);
        _gl.Uniform1(_uUpSrc, 0);
        _gl.ActiveTexture(TextureUnit.Texture1);
        _gl.BindTexture(TextureTarget.Texture2D, _hdLookupTex);
        _gl.Uniform1(_uUpHdLookup, 1);
        _gl.ActiveTexture(TextureUnit.Texture2);
        _gl.BindTexture(TextureTarget.Texture2D, _hdAtlasTex);
        _gl.Uniform1(_uUpHdAtlas, 2);
        _gl.Uniform2(_uUpSrcSize, (float)_srcW, (float)Vdp.ScreenHeight);
        _gl.Uniform2(_uUpDstSize, (float)_upscaleW, (float)_upscaleH);
        _gl.Uniform1(_uUpFilter, (int)gfx.Filter);
        _gl.Uniform1(_uUpRemaster, gfx.RemasterGraphics ? 1 : 0);
        _gl.Uniform1(_uUpSat, gfx.Saturation);
        _gl.Uniform1(_uUpInk, gfx.InkStrength);
        _gl.Uniform1(_uUpScan, gfx.ScanlineIntensity);
        _gl.Uniform1(_uUpVectorInk, gfx.VectorInkOutline ? 1 : 0);
        _gl.Uniform1(_uUpUseHdAssets, gfx.UseTexturePacks ? 1 : 0);
        _gl.Uniform1(_uUpDeDither, gfx.DeDithering ? 1 : 0);
        _gl.DrawArrays(PrimitiveType.Triangles, 0, 3);

        // Pass 2b/c/d: Selective Dynamic Bloom (quarter-res separable Gaussian)
        if (gfx.SelectiveBloom)
        {
            _gl.BindFramebuffer(FramebufferTarget.Framebuffer, _bloomFboA);
            _gl.Viewport(0, 0, (uint)_bloomW, (uint)_bloomH);
            _gl.UseProgram(_bloomExtractProg);
            _gl.ActiveTexture(TextureUnit.Texture0);
            _gl.BindTexture(TextureTarget.Texture2D, _upscaleTex);
            _gl.Uniform1(_uBloomExtTex, 0);
            _gl.DrawArrays(PrimitiveType.Triangles, 0, 3);

            _gl.UseProgram(_bloomBlurProg);
            _gl.Uniform2(_uBlurTexel, 1f / _bloomW, 1f / _bloomH);

            _gl.BindFramebuffer(FramebufferTarget.Framebuffer, _bloomFboB);
            _gl.BindTexture(TextureTarget.Texture2D, _bloomTexA);
            _gl.Uniform1(_uBlurTex, 0);
            _gl.Uniform2(_uBlurDir, 1f, 0f);
            _gl.DrawArrays(PrimitiveType.Triangles, 0, 3);

            _gl.BindFramebuffer(FramebufferTarget.Framebuffer, _bloomFboA);
            _gl.BindTexture(TextureTarget.Texture2D, _bloomTexB);
            _gl.Uniform1(_uBlurTex, 0);
            _gl.Uniform2(_uBlurDir, 0f, 1f);
            _gl.DrawArrays(PrimitiveType.Triangles, 0, 3);
        }

        // Pass 3: AA + Selective Bloom -> Screen
        _gl.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
        _gl.Viewport(0, 0, (uint)winW, (uint)winH);
        _gl.ClearColor(0.04f, 0.04f, 0.05f, 1f);
        _gl.Clear(ClearBufferMask.ColorBufferBit);

        var vp = ComputeViewport(winW, winH, gfx.Aspect, _srcW);
        LastViewport = vp;
        _gl.Viewport(vp.x, vp.y, (uint)vp.w, (uint)vp.h);
        _gl.UseProgram(_aaProg);
        _gl.ActiveTexture(TextureUnit.Texture0);
        _gl.BindTexture(TextureTarget.Texture2D, _upscaleTex);
        _gl.Uniform1(_uAaTex, 0);
        _gl.ActiveTexture(TextureUnit.Texture1);
        _gl.BindTexture(TextureTarget.Texture2D, _bloomTexA);
        _gl.Uniform1(_uAaBloomTex, 1);

        _gl.Uniform2(_uAaSize, (float)_upscaleW, (float)_upscaleH);
        _gl.Uniform1(_uAaMode, (int)gfx.AntiAliasing);
        _gl.Uniform1(_uAaBloomEn, gfx.SelectiveBloom ? 1 : 0);
        _gl.DrawArrays(PrimitiveType.Triangles, 0, 3);

        _gl.Viewport(0, 0, (uint)winW, (uint)winH);
    }

    private static (int x, int y, int w, int h) ComputeViewport(int winW, int winH, AspectMode mode, int srcW)
    {
        if (winW <= 0 || winH <= 0) return (0, 0, 1, 1);
        if (mode == AspectMode.Stretch) return (0, 0, winW, winH);

        if (mode == AspectMode.PixelPerfect)
        {
            int intScale = Math.Max(1, Math.Min(winW / srcW, winH / Vdp.ScreenHeight));
            int pw = srcW * intScale;
            int ph = Vdp.ScreenHeight * intScale;
            if (pw <= winW && ph <= winH)
                return ((winW - pw) / 2, (winH - ph) / 2, pw, ph);
        }

        float targetRatio = mode switch
        {
            AspectMode.Widescreen16x9 => 16f / 9f,
            AspectMode.Widescreen16x10 => 16f / 10f,
            AspectMode.Ultrawide21x9 => 21f / 9f,
            AspectMode.SuperUltrawide32x9 => 32f / 9f,
            AspectMode.Original4x3 => 4f / 3f,
            _ => srcW / (float)Vdp.ScreenHeight,
        };

        float winRatio = winW / (float)winH;
        if (winRatio > targetRatio)
        {
            int w = (int)Math.Round(winH * targetRatio);
            return ((winW - w) / 2, 0, w, winH);
        }
        int h = (int)Math.Round(winW / targetRatio);
        return (0, (winH - h) / 2, winW, h);
    }

    private void EnsureSourceTargets(int srcWidth)
    {
        if (_srcW == srcWidth && _prevTex != 0) return;
        _srcW = srcWidth;

        if (_prevTex != 0) _gl.DeleteTexture(_prevTex);
        if (_currTex != 0) _gl.DeleteTexture(_currTex);
        if (_layerTex != 0) _gl.DeleteTexture(_layerTex);
        if (_hdLookupTex != 0) _gl.DeleteTexture(_hdLookupTex);
        if (_interpFbo != 0) _gl.DeleteFramebuffer(_interpFbo);
        if (_interpTex != 0) _gl.DeleteTexture(_interpTex);

        _prevTex = CreateTexture(_srcW, Vdp.ScreenHeight, TextureMinFilter.Nearest, TextureMagFilter.Nearest);
        _currTex = CreateTexture(_srcW, Vdp.ScreenHeight, TextureMinFilter.Nearest, TextureMagFilter.Nearest);
        _layerTex = CreateLayerTexture(_srcW, Vdp.ScreenHeight);
        _hdLookupTex = CreateHdLookupTexture(_srcW, Vdp.ScreenHeight);
        _interpTex = CreateTexture(_srcW, Vdp.ScreenHeight, TextureMinFilter.Linear, TextureMagFilter.Linear);
        _interpFbo = CreateFbo(_interpTex);
        _upscaleW = 0;
    }

    private uint CreateHdLookupTexture(int w, int h)
    {
        uint tex = _gl.GenTexture();
        _gl.BindTexture(TextureTarget.Texture2D, tex);
        _gl.TexImage2D(TextureTarget.Texture2D, 0, InternalFormat.R32ui, (uint)w, (uint)h, 0,
            PixelFormat.RedInteger, PixelType.UnsignedInt, null);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Nearest);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Nearest);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
        return tex;
    }

    private uint CreateHdAtlasTexture()
    {
        uint tex = _gl.GenTexture();
        _gl.BindTexture(TextureTarget.Texture2D, tex);
        const uint atlasPx = TexturePackRuntime.AtlasGridCols * TexturePackRuntime.AtlasTileSize;
        _gl.TexImage2D(TextureTarget.Texture2D, 0, InternalFormat.Rgba8,
            atlasPx, atlasPx, 0, PixelFormat.Rgba, PixelType.UnsignedByte, null);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Linear);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
        return tex;
    }

    private void ResizeUpscaleTarget(int targetW, int targetH)
    {
        if (_upscaleFbo != 0) _gl.DeleteFramebuffer(_upscaleFbo);
        if (_upscaleTex != 0) _gl.DeleteTexture(_upscaleTex);
        if (_bloomFboA != 0) _gl.DeleteFramebuffer(_bloomFboA);
        if (_bloomTexA != 0) _gl.DeleteTexture(_bloomTexA);
        if (_bloomFboB != 0) _gl.DeleteFramebuffer(_bloomFboB);
        if (_bloomTexB != 0) _gl.DeleteTexture(_bloomTexB);

        _upscaleW = targetW;
        _upscaleH = targetH;
        _upscaleTex = CreateTexture(_upscaleW, _upscaleH, TextureMinFilter.Linear, TextureMagFilter.Linear);
        _upscaleFbo = CreateFbo(_upscaleTex);

        _bloomW = Math.Max(64, _upscaleW / 4);
        _bloomH = Math.Max(64, _upscaleH / 4);
        _bloomTexA = CreateTexture(_bloomW, _bloomH, TextureMinFilter.Linear, TextureMagFilter.Linear);
        _bloomFboA = CreateFbo(_bloomTexA);
        _bloomTexB = CreateTexture(_bloomW, _bloomH, TextureMinFilter.Linear, TextureMagFilter.Linear);
        _bloomFboB = CreateFbo(_bloomTexB);
    }

    private uint CreateLayerTexture(int w, int h)
    {
        uint tex = _gl.GenTexture();
        _gl.BindTexture(TextureTarget.Texture2D, tex);
        _gl.TexImage2D(TextureTarget.Texture2D, 0, InternalFormat.R8, (uint)w, (uint)h, 0,
            PixelFormat.Red, PixelType.UnsignedByte, null);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Nearest);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Nearest);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
        return tex;
    }

    private uint CreateTexture(int w, int h, TextureMinFilter min, TextureMagFilter mag)
    {
        uint tex = _gl.GenTexture();
        _gl.BindTexture(TextureTarget.Texture2D, tex);
        _gl.TexImage2D(TextureTarget.Texture2D, 0, InternalFormat.Rgba8, (uint)w, (uint)h, 0,
            PixelFormat.Rgba, PixelType.UnsignedByte, null);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)min);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)mag);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
        return tex;
    }

    private uint CreateFbo(uint tex)
    {
        uint fbo = _gl.GenFramebuffer();
        _gl.BindFramebuffer(FramebufferTarget.Framebuffer, fbo);
        _gl.FramebufferTexture2D(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0,
            TextureTarget.Texture2D, tex, 0);
        _gl.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
        return fbo;
    }

    private uint LinkProgram(string vertName, string fragName)
    {
        uint vs = CompileShader(ShaderType.VertexShader, LoadShader(vertName));
        uint fs = CompileShader(ShaderType.FragmentShader, LoadShader(fragName));
        uint prog = _gl.CreateProgram();
        _gl.AttachShader(prog, vs);
        _gl.AttachShader(prog, fs);
        _gl.LinkProgram(prog);
        _gl.GetProgram(prog, ProgramPropertyARB.LinkStatus, out int status);
        if (status == 0)
            throw new InvalidOperationException($"Shader link error ({vertName}+{fragName}): {_gl.GetProgramInfoLog(prog)}");
        _gl.DeleteShader(vs);
        _gl.DeleteShader(fs);
        return prog;
    }

    private uint CompileShader(ShaderType type, string src)
    {
        uint s = _gl.CreateShader(type);
        _gl.ShaderSource(s, src);
        _gl.CompileShader(s);
        _gl.GetShader(s, ShaderParameterName.CompileStatus, out int status);
        if (status == 0)
            throw new InvalidOperationException($"Shader compile error ({type}): {_gl.GetShaderInfoLog(s)}");
        return s;
    }

    internal static string LoadShader(string fileName)
    {
        var asm = Assembly.GetExecutingAssembly();
        string? resName = asm.GetManifestResourceNames()
            .FirstOrDefault(n => n.EndsWith(fileName, StringComparison.OrdinalIgnoreCase));
        if (resName == null) throw new FileNotFoundException($"Missing embedded shader {fileName}");
        using var s = asm.GetManifestResourceStream(resName)!;
        using var r = new StreamReader(s);
        return r.ReadToEnd();
    }

    public void Dispose()
    {
        _gl.DeleteProgram(_interpProg);
        _gl.DeleteProgram(_upscaleProg);
        _gl.DeleteProgram(_bloomExtractProg);
        _gl.DeleteProgram(_bloomBlurProg);
        _gl.DeleteProgram(_aaProg);
        _gl.DeleteFramebuffer(_interpFbo);
        _gl.DeleteFramebuffer(_upscaleFbo);
        _gl.DeleteFramebuffer(_bloomFboA);
        _gl.DeleteFramebuffer(_bloomFboB);
        _gl.DeleteTexture(_prevTex);
        _gl.DeleteTexture(_currTex);
        _gl.DeleteTexture(_layerTex);
        _gl.DeleteTexture(_hdLookupTex);
        _gl.DeleteTexture(_hdAtlasTex);
        _gl.DeleteTexture(_interpTex);
        _gl.DeleteTexture(_upscaleTex);
        _gl.DeleteTexture(_bloomTexA);
        _gl.DeleteTexture(_bloomTexB);
        _gl.DeleteVertexArray(_emptyVao);
    }
}
