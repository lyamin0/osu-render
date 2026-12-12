using Silk.NET.OpenGL;

namespace OsuRender.App.Graphics;

public sealed class GlFramebuffer : IDisposable
{
    private readonly GL _gl;
    private readonly InternalFormat _colorFormat;
    private bool _disposed;
    private bool _lastResolvedFlipped;

    public int Width { get; }
    public int Height { get; }
    public int Samples { get; }

    public uint Fbo { get; private set; }
    public uint ColorTexture { get; private set; }
    private uint _msaaColorRbo;
    private uint _depthRbo;
    private uint _resolveFbo;
    private uint _flipFbo;
    private uint _flipColorTexture;

    public unsafe GlFramebuffer(
        GL gl,
        int width,
        int height,
        int samples = 0,
        bool withDepth = false,
        InternalFormat colorFormat = InternalFormat.Rgba8,
        bool withFlipTarget = false)
    {
        _gl = gl;
        _colorFormat = colorFormat;
        Width = Math.Max(1, width);
        Height = Math.Max(1, height);

        if (samples > 1)
        {
            const uint GlMaxSamples = 0x8D57; // GL_MAX_SAMPLES
            _gl.GetInteger((GetPName)GlMaxSamples, out int maxSamples);
            Samples = maxSamples > 1 ? Math.Min(samples, maxSamples) : 0;
        }
        else
        {
            Samples = 0;
        }

        try
        {
            Fbo = _gl.GenFramebuffer();
            _gl.BindFramebuffer(FramebufferTarget.Framebuffer, Fbo);

            if (Samples > 1)
            {
                _msaaColorRbo = _gl.GenRenderbuffer();
                _gl.BindRenderbuffer(RenderbufferTarget.Renderbuffer, _msaaColorRbo);
                _gl.RenderbufferStorageMultisample(RenderbufferTarget.Renderbuffer, (uint)Samples, _colorFormat, (uint)Width, (uint)Height);
                _gl.FramebufferRenderbuffer(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0, RenderbufferTarget.Renderbuffer, _msaaColorRbo);

                if (withDepth)
                {
                    _depthRbo = _gl.GenRenderbuffer();
                    _gl.BindRenderbuffer(RenderbufferTarget.Renderbuffer, _depthRbo);
                    _gl.RenderbufferStorageMultisample(RenderbufferTarget.Renderbuffer, (uint)Samples, InternalFormat.DepthComponent24, (uint)Width, (uint)Height);
                    _gl.FramebufferRenderbuffer(FramebufferTarget.Framebuffer, FramebufferAttachment.DepthAttachment, RenderbufferTarget.Renderbuffer, _depthRbo);
                }

                ValidateStatus("MSAA FBO");

                // Single-sample resolve target
                _resolveFbo = _gl.GenFramebuffer();
                _gl.BindFramebuffer(FramebufferTarget.Framebuffer, _resolveFbo);
                ColorTexture = CreateColorTexture(_colorFormat);
                ValidateStatus("Resolve FBO");
            }
            else
            {
                ColorTexture = CreateColorTexture(_colorFormat);
                if (withDepth)
                {
                    _depthRbo = _gl.GenRenderbuffer();
                    _gl.BindRenderbuffer(RenderbufferTarget.Renderbuffer, _depthRbo);
                    _gl.RenderbufferStorage(RenderbufferTarget.Renderbuffer, InternalFormat.DepthComponent24, (uint)Width, (uint)Height);
                    _gl.FramebufferRenderbuffer(FramebufferTarget.Framebuffer, FramebufferAttachment.DepthAttachment, RenderbufferTarget.Renderbuffer, _depthRbo);
                }

                ValidateStatus("Primary FBO");
            }

            if (withFlipTarget)
            {
                _flipFbo = _gl.GenFramebuffer();
                _gl.BindFramebuffer(FramebufferTarget.Framebuffer, _flipFbo);
                _flipColorTexture = CreateColorTexture(_colorFormat);
                ValidateStatus("Flip FBO");
            }

            _gl.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private void ValidateStatus(string label)
    {
        GLEnum status = _gl.CheckFramebufferStatus(FramebufferTarget.Framebuffer);
        if (status != GLEnum.FramebufferComplete)
            throw new InvalidOperationException($"{label} incomplete: {status}");
    }

    private unsafe uint CreateColorTexture(InternalFormat format)
    {
        uint tex = _gl.GenTexture();
        _gl.BindTexture(TextureTarget.Texture2D, tex);
        if (format == InternalFormat.R16f)
        {
            _gl.TexImage2D(TextureTarget.Texture2D, 0, InternalFormat.R16f, (uint)Width, (uint)Height, 0,
                PixelFormat.Red, PixelType.HalfFloat, null);
        }
        else if (format == InternalFormat.Rgba16f)
        {
            _gl.TexImage2D(TextureTarget.Texture2D, 0, InternalFormat.Rgba16f, (uint)Width, (uint)Height, 0,
                PixelFormat.Rgba, PixelType.HalfFloat, null);
        }
        else
        {
            _gl.TexImage2D(TextureTarget.Texture2D, 0, InternalFormat.Rgba8, (uint)Width, (uint)Height, 0,
                PixelFormat.Rgba, PixelType.UnsignedByte, null);
        }
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Linear);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
        _gl.FramebufferTexture2D(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0, TextureTarget.Texture2D, tex, 0);
        return tex;
    }

    public void Bind()
    {
        _gl.BindFramebuffer(FramebufferTarget.Framebuffer, Fbo);
        _gl.Viewport(0, 0, (uint)Width, (uint)Height);
    }

    public void Resolve(bool flipY = false)
    {
        uint srcFbo = Fbo;
        if (Samples > 1)
        {
            _gl.BindFramebuffer(FramebufferTarget.ReadFramebuffer, Fbo);
            _gl.BindFramebuffer(FramebufferTarget.DrawFramebuffer, _resolveFbo);
            _gl.BlitFramebuffer(0, 0, Width, Height, 0, 0, Width, Height, ClearBufferMask.ColorBufferBit, BlitFramebufferFilter.Nearest);
            srcFbo = _resolveFbo;
        }

        if (flipY && _flipFbo != 0)
        {
            _gl.BindFramebuffer(FramebufferTarget.ReadFramebuffer, srcFbo);
            _gl.BindFramebuffer(FramebufferTarget.DrawFramebuffer, _flipFbo);
            _gl.BlitFramebuffer(0, Height, Width, 0, 0, 0, Width, Height, ClearBufferMask.ColorBufferBit, BlitFramebufferFilter.Nearest);
            _lastResolvedFlipped = true;
        }
        else
        {
            _lastResolvedFlipped = false;
        }

        _gl.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
    }

    public uint OutputFbo => Samples > 1 ? _resolveFbo : Fbo;

    public void BlitFrom(uint srcReadFbo, bool flipY = false)
    {
        uint dstFbo = flipY && _flipFbo != 0 ? _flipFbo : OutputFbo;
        _gl.BindFramebuffer(FramebufferTarget.ReadFramebuffer, srcReadFbo);
        _gl.BindFramebuffer(FramebufferTarget.DrawFramebuffer, dstFbo);
        if (flipY && _flipFbo != 0)
        {
            _gl.BlitFramebuffer(0, Height, Width, 0, 0, 0, Width, Height, ClearBufferMask.ColorBufferBit, BlitFramebufferFilter.Nearest);
            _lastResolvedFlipped = true;
        }
        else
        {
            _gl.BlitFramebuffer(0, 0, Width, Height, 0, 0, Width, Height, ClearBufferMask.ColorBufferBit, BlitFramebufferFilter.Nearest);
            _lastResolvedFlipped = false;
        }
        _gl.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
    }

    public uint ReadbackFbo => _lastResolvedFlipped && _flipFbo != 0
        ? _flipFbo
        : (Samples > 1 ? _resolveFbo : Fbo);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (ColorTexture != 0) { _gl.DeleteTexture(ColorTexture); ColorTexture = 0; }
        if (_flipColorTexture != 0) { _gl.DeleteTexture(_flipColorTexture); _flipColorTexture = 0; }
        if (_msaaColorRbo != 0) { _gl.DeleteRenderbuffer(_msaaColorRbo); _msaaColorRbo = 0; }
        if (_depthRbo != 0) { _gl.DeleteRenderbuffer(_depthRbo); _depthRbo = 0; }
        if (_resolveFbo != 0) { _gl.DeleteFramebuffer(_resolveFbo); _resolveFbo = 0; }
        if (_flipFbo != 0) { _gl.DeleteFramebuffer(_flipFbo); _flipFbo = 0; }
        if (Fbo != 0) { _gl.DeleteFramebuffer(Fbo); Fbo = 0; }
    }
}
