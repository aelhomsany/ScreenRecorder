using System.Numerics;
using System.Runtime.InteropServices;
using Vortice.D3DCompiler;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace ScreenRecorder.Recording;

/// <summary>
/// Crops and scales a captured BGRA picture and converts it to NV12 (BT.709, video range), the format
/// video encoders take, all on the GPU. Anything that doesn't fill the output is black.
/// </summary>
internal sealed class FrameConverter : IDisposable
{
    private const string Shader = """
        Texture2D picture : register(t0);
        SamplerState smooth : register(s0);
        cbuffer Crop : register(b0) { float2 offset; float2 scale; };

        struct Vertex { float4 position : SV_Position; float2 uv : TEXCOORD0; };

        // One triangle that covers the whole viewport.
        Vertex VS(uint id : SV_VertexID)
        {
            Vertex v;
            v.uv = float2((id << 1) & 2, id & 2);
            v.position = float4(v.uv * float2(2, -2) + float2(-1, 1), 0, 1);
            return v;
        }

        static const float3 luma = float3(0.2126, 0.7152, 0.0722);

        float Y(Vertex v) : SV_Target
        {
            float3 c = picture.Sample(smooth, offset + v.uv * scale).rgb;
            return (16.0 + 219.0 * dot(c, luma)) / 255.0;
        }

        float2 UV(Vertex v) : SV_Target
        {
            float3 c = picture.Sample(smooth, offset + v.uv * scale).rgb;
            float y = dot(c, luma);
            return (128.0 + 224.0 * float2((c.b - y) / 1.8556, (c.r - y) / 1.5748)) / 255.0;
        }
        """;

    private readonly GraphicsDevice device;
    private readonly ID3D11VertexShader vertexShader;
    private readonly ID3D11PixelShader lumaShader, chromaShader;
    private readonly ID3D11SamplerState sampler;
    private readonly ID3D11Buffer crop;
    private readonly int width, height;

    public FrameConverter(GraphicsDevice device, int width, int height)
    {
        this.device = device;
        (this.width, this.height) = (width, height);
        var d3d = device.Device;
        vertexShader = d3d.CreateVertexShader(Compiler.Compile(Shader, "VS", "convert.hlsl", "vs_4_0").Span);
        lumaShader = d3d.CreatePixelShader(Compiler.Compile(Shader, "Y", "convert.hlsl", "ps_4_0").Span);
        chromaShader = d3d.CreatePixelShader(Compiler.Compile(Shader, "UV", "convert.hlsl", "ps_4_0").Span);
        sampler = d3d.CreateSamplerState(new SamplerDescription(
            Filter.MinMagMipLinear, TextureAddressMode.Clamp, TextureAddressMode.Clamp, TextureAddressMode.Clamp));
        crop = d3d.CreateBuffer(16, BindFlags.ConstantBuffer);
    }

    /// <summary>`source` is the part of `picture` to use. `slice` is the array slice of `output` to draw into.</summary>
    public void Convert(ID3D11Texture2D picture, PixelRect source, ID3D11Texture2D output, int slice)
    {
        device.Lock.Enter();
        try { Draw(picture, source, output, slice); }
        finally { device.Lock.Leave(); }
    }

    private void Draw(ID3D11Texture2D picture, PixelRect source, ID3D11Texture2D output, int slice)
    {
        var (d3d, context) = (device.Device, device.Context);
        var size = picture.Description;
        var values = new Vector4(
            (float)source.X / size.Width, (float)source.Y / size.Height,
            (float)source.Width / size.Width, (float)source.Height / size.Height);
        context.UpdateSubresource(in values, crop);

        using var input = d3d.CreateShaderResourceView(picture);
        var isArray = output.Description.ArraySize > 1;
        using var lumaPlane = d3d.CreateRenderTargetView(output, Plane(output, Format.R8_UNorm, isArray, slice));
        using var chromaPlane = d3d.CreateRenderTargetView(output, Plane(output, Format.R8G8_UNorm, isArray, slice));

        // Keep the picture's shape: it only differs from the output's if a recorded window was resized.
        var fit = Math.Min((float)width / source.Width, (float)height / source.Height);
        var (w, h) = (source.Width * fit, source.Height * fit);
        if (Math.Abs(w - width) < 3) w = width;
        if (Math.Abs(h - height) < 3) h = height;
        // Even offsets, so luma and chroma line up.
        var (x, y) = (MathF.Floor((width - w) / 4) * 2, MathF.Floor((height - h) / 4) * 2);

        context.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        context.VSSetShader(vertexShader);
        context.PSSetSampler(0, sampler);
        context.PSSetConstantBuffer(0, crop);
        context.PSSetShaderResource(0, input);

        context.ClearRenderTargetView(lumaPlane, new Color4(16 / 255f, 0, 0, 1));
        context.OMSetRenderTargets(lumaPlane);
        context.RSSetViewport(x, y, w, h);
        context.PSSetShader(lumaShader);
        context.Draw(3, 0);

        context.ClearRenderTargetView(chromaPlane, new Color4(128 / 255f, 128 / 255f, 0, 1));
        context.OMSetRenderTargets(chromaPlane);
        context.RSSetViewport(x / 2, y / 2, w / 2, h / 2);
        context.PSSetShader(chromaShader);
        context.Draw(3, 0);

        context.ClearState();
        context.Flush();
    }

    private static RenderTargetViewDescription Plane(ID3D11Texture2D texture, Format format, bool isArray, int slice) =>
        new(texture, isArray ? RenderTargetViewDimension.Texture2DArray : RenderTargetViewDimension.Texture2D, format, 0, (uint)slice, 1);

    public void Dispose()
    {
        crop.Dispose();
        sampler.Dispose();
        chromaShader.Dispose();
        lumaShader.Dispose();
        vertexShader.Dispose();
    }
}
