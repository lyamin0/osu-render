using Silk.NET.OpenGL;
using OsuRender.Core.Skinning;
using StbImageSharp;

namespace OsuRender.App.Graphics;

public sealed class GlTexture : IDisposable
{
    private readonly GL _gl;
    public uint Handle { get; }
    public int Width { get; }
    public int Height { get; }
    public float LogicalWidth { get; }
    public float LogicalHeight { get; }

    public unsafe GlTexture(GL gl, int width, int height, ReadOnlySpan<byte> rgba, bool is2x = false, bool mipmaps = true)
    {
        _gl = gl;
        Width = width;
        Height = height;
        LogicalWidth = is2x ? width * 0.5f : width;
        LogicalHeight = is2x ? height * 0.5f : height;

        Handle = _gl.GenTexture();
        _gl.BindTexture(TextureTarget.Texture2D, Handle);

        fixed (byte* ptr = rgba)
        {
            _gl.TexImage2D(TextureTarget.Texture2D, 0, InternalFormat.Rgba8, (uint)width, (uint)height, 0,
                PixelFormat.Rgba, PixelType.UnsignedByte, ptr);
        }

        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);

        if (mipmaps)
        {
            _gl.GenerateMipmap(TextureTarget.Texture2D);
            _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.LinearMipmapLinear);
        }
        else
        {
            _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Linear);
        }
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
        _gl.BindTexture(TextureTarget.Texture2D, 0);
    }

    public static GlTexture FromSkinImage(GL gl, SkinImage img) =>
        new(gl, img.Width, img.Height, img.RgbaPixels, img.Is2x);

    public static GlTexture CreateWhite1x1(GL gl) =>
        new(gl, 1, 1, new byte[] { 255, 255, 255, 255 }, is2x: false, mipmaps: false);

    public static GlTexture? TryFromImageFile(GL gl, string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            using var fs = File.OpenRead(path);
            var img = ImageResult.FromStream(fs, ColorComponents.RedGreenBlueAlpha);
            if (img.Width <= 0 || img.Height <= 0) return null;
            return new GlTexture(gl, img.Width, img.Height, img.Data, is2x: false, mipmaps: true);
        }
        catch
        {
            return null;
        }
    }

    public void Bind(TextureUnit unit = TextureUnit.Texture0)
    {
        _gl.ActiveTexture(unit);
        _gl.BindTexture(TextureTarget.Texture2D, Handle);
    }

    public void Dispose() => _gl.DeleteTexture(Handle);
}
