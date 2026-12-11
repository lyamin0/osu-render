using Silk.NET.OpenGL;

namespace OsuRender.App.Graphics;

public sealed class GlFramebuffer : IDisposable
{
    private readonly GL _gl;
    public int Width { get; }
    public int Height { get; }
    public int Samples { get; }

    public uint Fbo { get; }
    public uint ColorTexture { get; private set; }
    private uint _msaaColorRbo;
    private uint _depthRbo;
    private uint _resolveFbo;

    public unsafe GlFramebuffer(GL gl, int width, int height, int samples = 0, bool withDepth = false)
    {
        _gl = gl;
        Width = Math.Max(1, width);
        Height = Math.Max(1, height);
        Samples = samples;

        Fbo = _gl.GenFramebuffer();
        _gl.BindFramebuffer(FramebufferTarget.Framebuffer, Fbo);

        if (samples > 1)
        {
            _msaaColorRbo = _gl.GenRenderbuffer();
            _gl.BindRenderbuffer(RenderbufferTarget.Renderbuffer, _msaaColorRbo);
            _gl.RenderbufferStorageMultisample(RenderbufferTarget.Renderbuffer, (uint)samples, InternalFormat.Rgba8, (uint)Width, (uint)Height);
            _gl.FramebufferRenderbuffer(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0, RenderbufferTarget.Renderbuffer, _msaaColorRbo);

            if (withDepth)
            {
                _depthRbo = _gl.GenRenderbuffer();
                _gl.BindRenderbuffer(RenderbufferTarget.Renderbuffer, _depthRbo);
                _gl.RenderbufferStorageMultisample(RenderbufferTarget.Renderbuffer, (uint)samples, InternalFormat.DepthComponent24, (uint)Width, (uint)Height);
                _gl.FramebufferRenderbuffer(FramebufferTarget.Framebuffer, FramebufferAttachment.DepthAttachment, RenderbufferTarget.Renderbuffer, _depthRbo);
            }

            // Single-sample resolve target
            _resolveFbo = _gl.GenFramebuffer();
            _gl.BindFramebuffer(FramebufferTarget.Framebuffer, _resolveFbo);
            CreateColorTexture();
            _gl.BindFramebuffer(FramebufferTarget.Framebuffer, Fbo);
        }
        else
        {
            CreateColorTexture();
            if (withDepth)
            {
                _depthRbo = _gl.GenRenderbuffer();
                _gl.BindRenderbuffer(RenderbufferTarget.Renderbuffer, _depthRbo);
                _gl.RenderbufferStorage(RenderbufferTarget.Renderbuffer, InternalFormat.DepthComponent24, (uint)Width, (uint)Height);
                _gl.FramebufferRenderbuffer(FramebufferTarget.Framebuffer, FramebufferAttachment.DepthAttachment, RenderbufferTarget.Renderbuffer, _depthRbo);
            }
        }

        _gl.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
    }

    private unsafe void CreateColorTexture()
    {
        ColorTexture = _gl.GenTexture();
        _gl.BindTexture(TextureTarget.Texture2D, ColorTexture);
        _gl.TexImage2D(TextureTarget.Texture2D, 0, InternalFormat.Rgba8, (uint)Width, (uint)Height, 0,
            PixelFormat.Rgba, PixelType.UnsignedByte, null);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Linear);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
        _gl.FramebufferTexture2D(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0, TextureTarget.Texture2D, ColorTexture, 0);
    }

    public void Bind()
    {
        _gl.BindFramebuffer(FramebufferTarget.Framebuffer, Fbo);
        _gl.Viewport(0, 0, (uint)Width, (uint)Height);
    }

    public void Resolve()
    {
        if (Samples <= 1) return;
        _gl.BindFramebuffer(FramebufferTarget.ReadFramebuffer, Fbo);
        _gl.BindFramebuffer(FramebufferTarget.DrawFramebuffer, _resolveFbo);
        _gl.BlitFramebuffer(0, 0, Width, Height, 0, 0, Width, Height, ClearBufferMask.ColorBufferBit, BlitFramebufferFilter.Linear);
        _gl.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
    }

    public uint ReadbackFbo => Samples > 1 ? _resolveFbo : Fbo;

    public void Dispose()
    {
        if (ColorTexture != 0) _gl.DeleteTexture(ColorTexture);
        if (_msaaColorRbo != 0) _gl.DeleteRenderbuffer(_msaaColorRbo);
        if (_depthRbo != 0) _gl.DeleteRenderbuffer(_depthRbo);
        if (_resolveFbo != 0) _gl.DeleteFramebuffer(_resolveFbo);
        _gl.DeleteFramebuffer(Fbo);
    }
}
