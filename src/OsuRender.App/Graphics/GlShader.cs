using System.Numerics;
using Silk.NET.OpenGL;

namespace OsuRender.App.Graphics;

public sealed class GlShader : IDisposable
{
    private readonly GL _gl;
    public uint Handle { get; }

    public GlShader(GL gl, string vertexSource, string fragmentSource)
    {
        _gl = gl;
        uint vert = Compile(ShaderType.VertexShader, vertexSource);
        uint frag = Compile(ShaderType.FragmentShader, fragmentSource);

        Handle = _gl.CreateProgram();
        _gl.AttachShader(Handle, vert);
        _gl.AttachShader(Handle, frag);
        _gl.LinkProgram(Handle);

        _gl.GetProgram(Handle, ProgramPropertyARB.LinkStatus, out int status);
        if (status == 0)
        {
            string log = _gl.GetProgramInfoLog(Handle);
            throw new InvalidOperationException($"Shader link failed: {log}");
        }

        _gl.DetachShader(Handle, vert);
        _gl.DetachShader(Handle, frag);
        _gl.DeleteShader(vert);
        _gl.DeleteShader(frag);
    }

    private uint Compile(ShaderType type, string src)
    {
        uint shader = _gl.CreateShader(type);
        _gl.ShaderSource(shader, src);
        _gl.CompileShader(shader);
        _gl.GetShader(shader, ShaderParameterName.CompileStatus, out int status);
        if (status == 0)
        {
            string log = _gl.GetShaderInfoLog(shader);
            throw new InvalidOperationException($"{type} compile failed: {log}");
        }
        return shader;
    }

    public void Use() => _gl.UseProgram(Handle);

    public unsafe void SetMatrix4(string name, Matrix4x4 mat)
    {
        int loc = _gl.GetUniformLocation(Handle, name);
        if (loc >= 0) _gl.UniformMatrix4(loc, 1, false, (float*)&mat);
    }

    public void SetVector4(string name, Vector4 v)
    {
        int loc = _gl.GetUniformLocation(Handle, name);
        if (loc >= 0) _gl.Uniform4(loc, v.X, v.Y, v.Z, v.W);
    }

    public void SetVector2(string name, Vector2 v)
    {
        int loc = _gl.GetUniformLocation(Handle, name);
        if (loc >= 0) _gl.Uniform2(loc, v.X, v.Y);
    }

    public void SetFloat(string name, float v)
    {
        int loc = _gl.GetUniformLocation(Handle, name);
        if (loc >= 0) _gl.Uniform1(loc, v);
    }

    public void SetInt(string name, int v)
    {
        int loc = _gl.GetUniformLocation(Handle, name);
        if (loc >= 0) _gl.Uniform1(loc, v);
    }

    public void Dispose() => _gl.DeleteProgram(Handle);
}
