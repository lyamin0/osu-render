using System.Numerics;
using Silk.NET.OpenGL;

namespace OsuRender.App.Graphics;

public sealed class GlShader : IDisposable
{
    private readonly GL _gl;
    private readonly Dictionary<string, int> _uniformCache = new(StringComparer.Ordinal);
    private bool _disposed;
    public uint Handle { get; }

    public GlShader(GL gl, string vertexSource, string fragmentSource)
    {
        _gl = gl;
        uint vert = 0;
        uint frag = 0;
        uint program = 0;

        try
        {
            vert = Compile(ShaderType.VertexShader, vertexSource);
            frag = Compile(ShaderType.FragmentShader, fragmentSource);

            program = _gl.CreateProgram();
            _gl.AttachShader(program, vert);
            _gl.AttachShader(program, frag);
            _gl.LinkProgram(program);

            _gl.GetProgram(program, ProgramPropertyARB.LinkStatus, out int status);
            if (status == 0)
            {
                string log = _gl.GetProgramInfoLog(program);
                throw new InvalidOperationException($"Shader link failed: {log}");
            }

            _gl.DetachShader(program, vert);
            _gl.DetachShader(program, frag);
            Handle = program;
            program = 0;
        }
        finally
        {
            if (program != 0) _gl.DeleteProgram(program);
            if (vert != 0) _gl.DeleteShader(vert);
            if (frag != 0) _gl.DeleteShader(frag);
        }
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
            _gl.DeleteShader(shader);
            throw new InvalidOperationException($"{type} compile failed: {log}");
        }
        return shader;
    }

    private int GetUniformLocation(string name)
    {
        if (_uniformCache.TryGetValue(name, out int loc))
            return loc;
        loc = _gl.GetUniformLocation(Handle, name);
        _uniformCache[name] = loc;
        return loc;
    }

    public void Use() => _gl.UseProgram(Handle);

    public unsafe void SetMatrix4(string name, Matrix4x4 mat)
    {
        int loc = GetUniformLocation(name);
        if (loc >= 0) _gl.UniformMatrix4(loc, 1, false, (float*)&mat);
    }

    public void SetVector4(string name, Vector4 v)
    {
        int loc = GetUniformLocation(name);
        if (loc >= 0) _gl.Uniform4(loc, v.X, v.Y, v.Z, v.W);
    }

    public void SetVector2(string name, Vector2 v)
    {
        int loc = GetUniformLocation(name);
        if (loc >= 0) _gl.Uniform2(loc, v.X, v.Y);
    }

    public void SetFloat(string name, float v)
    {
        int loc = GetUniformLocation(name);
        if (loc >= 0) _gl.Uniform1(loc, v);
    }

    public void SetInt(string name, int v)
    {
        int loc = GetUniformLocation(name);
        if (loc >= 0) _gl.Uniform1(loc, v);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _gl.DeleteProgram(Handle);
    }
}
