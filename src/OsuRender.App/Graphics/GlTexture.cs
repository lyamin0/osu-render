using System.Buffers;
using Silk.NET.OpenGL;
using OsuRender.Core.Skinning;
using StbImageSharp;

namespace OsuRender.App.Graphics;

public sealed class GlTexture : IDisposable
{
    private const uint GlTextureMaxAnisotropyExt = 0x84FE;
    private const uint GlMaxTextureMaxAnisotropyExt = 0x84FF;

    private readonly GL _gl;
    private bool _disposed;
    public uint Handle { get; }
    public int Width { get; }
    public int Height { get; }
    public float LogicalWidth { get; }
    public float LogicalHeight { get; }

    public unsafe GlTexture(GL gl, int width, int height, ReadOnlySpan<byte> rgba, bool is2x = false, bool mipmaps = true, bool premultiplyAlpha = true)
    {
        _gl = gl;
        Width = width;
        Height = height;
        LogicalWidth = is2x ? width * 0.5f : width;
        LogicalHeight = is2x ? height * 0.5f : height;

        Handle = _gl.GenTexture();
        _gl.BindTexture(TextureTarget.Texture2D, Handle);

        byte[]? rented = null;
        try
        {
            ReadOnlySpan<byte> uploadSpan = rgba;
            if (premultiplyAlpha && rgba.Length >= width * height * 4)
            {
                int byteCount = width * height * 4;
                rented = ArrayPool<byte>.Shared.Rent(byteCount);
                for (int i = 0; i < byteCount; i += 4)
                {
                    byte a = rgba[i + 3];
                    if (a == 255)
                    {
                        rented[i] = rgba[i];
                        rented[i + 1] = rgba[i + 1];
                        rented[i + 2] = rgba[i + 2];
                        rented[i + 3] = 255;
                    }
                    else if (a == 0)
                    {
                        rented[i] = 0;
                        rented[i + 1] = 0;
                        rented[i + 2] = 0;
                        rented[i + 3] = 0;
                    }
                    else
                    {
                        rented[i] = (byte)((rgba[i] * a + 127) / 255);
                        rented[i + 1] = (byte)((rgba[i + 1] * a + 127) / 255);
                        rented[i + 2] = (byte)((rgba[i + 2] * a + 127) / 255);
                        rented[i + 3] = a;
                    }
                }
                uploadSpan = rented.AsSpan(0, byteCount);
            }

            fixed (byte* ptr = uploadSpan)
            {
                _gl.TexImage2D(TextureTarget.Texture2D, 0, InternalFormat.Rgba8, (uint)width, (uint)height, 0,
                    PixelFormat.Rgba, PixelType.UnsignedByte, ptr);
            }
        }
        finally
        {
            if (rented != null)
                ArrayPool<byte>.Shared.Return(rented);
        }

        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);

        if (mipmaps)
        {
            _gl.GenerateMipmap(TextureTarget.Texture2D);
            _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.LinearMipmapLinear);

            while (_gl.GetError() != GLEnum.NoError) { }
            _gl.GetFloat((GetPName)GlMaxTextureMaxAnisotropyExt, out float maxAniso);
            if (_gl.GetError() == GLEnum.NoError && maxAniso > 1f)
            {
                _gl.TexParameter(TextureTarget.Texture2D, (TextureParameterName)GlTextureMaxAnisotropyExt, MathF.Min(maxAniso, 8f));
                while (_gl.GetError() != GLEnum.NoError) { }
            }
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
        new(gl, 1, 1, new byte[] { 255, 255, 255, 255 }, is2x: false, mipmaps: false, premultiplyAlpha: false);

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

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _gl.DeleteTexture(Handle);
    }
}
