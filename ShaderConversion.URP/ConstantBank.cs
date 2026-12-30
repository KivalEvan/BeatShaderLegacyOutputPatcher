using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace ShaderConversion.URP;

internal sealed class ConstantBank : IDisposable
{
    private readonly int _id, _size;
    private GraphicsBuffer? _buffer;
    internal bool Released => _buffer == null;
    internal readonly Vector4[] Rows;

    internal ConstantBank(string name, int size)
    {
        _id = Shader.PropertyToID(name);
        _size = size;
        Rows = new Vector4[size / 16];
        _buffer = new GraphicsBuffer(GraphicsBuffer.Target.Constant, Rows.Length, 16);
    }

    internal void Bind(CommandBuffer cmd)
    {
        // Upload in command order so a later view cannot replace a queued camera.
        var buffer = _buffer;
        if (buffer == null) return;
        cmd.SetBufferData(buffer, Rows);
        cmd.SetGlobalConstantBuffer(buffer, _id, 0, _size);
    }

    internal void Unbind(CommandBuffer cmd) => cmd.SetGlobalConstantBuffer((GraphicsBuffer)null!, _id, 0, 0);

    public void Dispose()
    {
        var buffer = _buffer;
        _buffer = null;
        if (buffer == null) return;
        Shader.SetGlobalConstantBuffer(_id, (GraphicsBuffer)null!, 0, 0);
        buffer.Dispose();
    }
}
