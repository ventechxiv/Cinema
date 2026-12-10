using System.Runtime.InteropServices;
using System.Text;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;
using static TerraFX.Interop.DirectX.DirectX;

namespace Cinema.Capture;

/// <summary>
/// Crops and scales a BGRA texture into a smaller BGRA render target on the GPU, then copies it into
/// a small ring of CPU-readable staging textures for the broadcaster. Downscaling by more than 2× uses
/// a 4-tap box filter on top of bilinear sampling so text doesn't shimmer as badly. All calls must be
/// made while holding <see cref="D3DContext.Gate"/>.
/// </summary>
internal sealed unsafe class GpuScaler : IDisposable
{
    public const int RingSize = 3;

    private const string Shader = """
        Texture2D src : register(t0);
        SamplerState samp : register(s0);
        cbuffer P : register(b0) { float4 rect; float4 texel; }; // rect: u0 v0 du dv; texel: 1/srcW 1/srcH, filter step (output px in source px)

        struct VSOut { float4 pos : SV_Position; float2 uv : TEXCOORD0; };

        VSOut VS(uint id : SV_VertexID)
        {
            // Fullscreen triangle.
            float2 t = float2((id << 1) & 2, id & 2);
            VSOut o;
            o.pos = float4(t * float2(2, -2) + float2(-1, 1), 0, 1);
            o.uv = rect.xy + t * rect.zw;
            return o;
        }

        float4 PS(VSOut i) : SV_Target
        {
            float2 o = texel.xy * texel.zw * 0.25;
            float4 c = src.Sample(samp, i.uv + float2(-o.x, -o.y)) + src.Sample(samp, i.uv + float2(o.x, -o.y))
                     + src.Sample(samp, i.uv + float2(-o.x, o.y)) + src.Sample(samp, i.uv + float2(o.x, o.y));
            return float4(c.rgb * 0.25, 1);
        }
        """;

    [StructLayout(LayoutKind.Sequential)]
    private struct Params
    {
        public float U0, V0, Du, Dv;
        public float TexelX, TexelY, StepX, StepY;
    }

    private readonly D3DContext d3d;
    private ID3D11VertexShader* vs;
    private ID3D11PixelShader* ps;
    private ID3D11Buffer* constants;
    private ID3D11SamplerState* sampler;
    private ID3D11Texture2D* target;
    private ID3D11RenderTargetView* rtv;
    private readonly ID3D11Texture2D*[] staging = new ID3D11Texture2D*[RingSize];

    /// <summary>The scaled picture (GPU only), for the hardware encoder. Valid until the size changes.</summary>
    public ID3D11Texture2D* Target => target;

    public int Width { get; private set; }
    public int Height { get; private set; }

    public GpuScaler(D3DContext d3d)
    {
        this.d3d = d3d;
        using var vsBlob = Compile("VS", "vs_4_0");
        using var psBlob = Compile("PS", "ps_4_0");
        ID3D11VertexShader* v;
        Marshal.ThrowExceptionForHR(d3d.Device->CreateVertexShader(vsBlob.Pointer, vsBlob.Size, null, &v));
        vs = v;
        ID3D11PixelShader* p;
        Marshal.ThrowExceptionForHR(d3d.Device->CreatePixelShader(psBlob.Pointer, psBlob.Size, null, &p));
        ps = p;

        var cbDesc = new D3D11_BUFFER_DESC
        {
            ByteWidth = (uint)sizeof(Params),
            Usage = D3D11_USAGE.D3D11_USAGE_DYNAMIC,
            BindFlags = (uint)D3D11_BIND_FLAG.D3D11_BIND_CONSTANT_BUFFER,
            CPUAccessFlags = (uint)D3D11_CPU_ACCESS_FLAG.D3D11_CPU_ACCESS_WRITE,
        };
        ID3D11Buffer* cb;
        Marshal.ThrowExceptionForHR(d3d.Device->CreateBuffer(&cbDesc, null, &cb));
        constants = cb;

        var samplerDesc = new D3D11_SAMPLER_DESC
        {
            Filter = D3D11_FILTER.D3D11_FILTER_MIN_MAG_MIP_LINEAR,
            AddressU = D3D11_TEXTURE_ADDRESS_MODE.D3D11_TEXTURE_ADDRESS_CLAMP,
            AddressV = D3D11_TEXTURE_ADDRESS_MODE.D3D11_TEXTURE_ADDRESS_CLAMP,
            AddressW = D3D11_TEXTURE_ADDRESS_MODE.D3D11_TEXTURE_ADDRESS_CLAMP,
            MaxLOD = float.MaxValue,
        };
        ID3D11SamplerState* s;
        Marshal.ThrowExceptionForHR(d3d.Device->CreateSamplerState(&samplerDesc, &s));
        sampler = s;
    }

    /// <summary>
    /// Scales the <paramref name="crop"/> rectangle of <paramref name="source"/> to the output size and
    /// copies the result to staging slot <paramref name="slot"/>. Caller holds the D3D gate.
    /// A87: with <paramref name="place"/> the source fills only that rectangle and the rest is black.
    /// </summary>
    public void Scale(ID3D11ShaderResourceView* source, int sourceWidth, int sourceHeight,
        int cropX, int cropY, int cropWidth, int cropHeight, int outWidth, int outHeight, int slot, bool readBack = true,
        (int X, int Y, int W, int H)? place = null)
    {
        EnsureTargets(outWidth, outHeight);
        var ctx = d3d.Context;
        var (px, py, pw, ph) = place ?? (0, 0, outWidth, outHeight);

        D3D11_MAPPED_SUBRESOURCE mapped;
        Marshal.ThrowExceptionForHR(ctx->Map((ID3D11Resource*)constants, 0, D3D11_MAP.D3D11_MAP_WRITE_DISCARD, 0, &mapped));
        *(Params*)mapped.pData = new Params
        {
            U0 = cropX / (float)sourceWidth,
            V0 = cropY / (float)sourceHeight,
            Du = cropWidth / (float)sourceWidth,
            Dv = cropHeight / (float)sourceHeight,
            TexelX = 1f / sourceWidth,
            TexelY = 1f / sourceHeight,
            // Spread the 4 taps over one output pixel's footprint only when shrinking by more than 2×.
            StepX = cropWidth / (float)pw > 2f ? cropWidth / (float)pw : 0f,
            StepY = cropHeight / (float)ph > 2f ? cropHeight / (float)ph : 0f,
        };
        ctx->Unmap((ID3D11Resource*)constants, 0);

        var view = rtv;
        ctx->OMSetRenderTargets(1, &view, null);
        if (pw != outWidth || ph != outHeight)
        {
            var black = stackalloc float[4] { 0f, 0f, 0f, 1f };
            ctx->ClearRenderTargetView(view, black);
        }
        var viewport = new D3D11_VIEWPORT(px, py, pw, ph, 0, 1);
        ctx->RSSetViewports(1, &viewport);
        ctx->IASetPrimitiveTopology(D3D_PRIMITIVE_TOPOLOGY.D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
        ctx->IASetInputLayout(null);
        ctx->VSSetShader(vs, null, 0);
        ctx->PSSetShader(ps, null, 0);
        var cb = constants;
        ctx->VSSetConstantBuffers(0, 1, &cb); // the vertex shader reads the crop rectangle
        ctx->PSSetConstantBuffers(0, 1, &cb);
        var smp = sampler;
        ctx->PSSetSamplers(0, 1, &smp);
        ctx->PSSetShaderResources(0, 1, &source);
        ctx->RSSetState(null);
        ctx->OMSetBlendState(null, null, 0xFFFFFFFF);
        ctx->Draw(3, 0);

        // Unbind so the source can be written again by the capture copy.
        ID3D11ShaderResourceView* none = null;
        ctx->PSSetShaderResources(0, 1, &none);
        ID3D11RenderTargetView* noTarget = null;
        ctx->OMSetRenderTargets(1, &noTarget, null);

        if (readBack) ctx->CopyResource((ID3D11Resource*)staging[slot], (ID3D11Resource*)target);
        ctx->Flush();
    }

    /// <summary>
    /// Maps a staging slot without waiting. Returns false while the GPU is still working on it.
    /// Caller holds the D3D gate and must call <see cref="Unmap"/> after a true result.
    /// </summary>
    public bool TryMap(int slot, out byte* data, out int rowPitch)
    {
        D3D11_MAPPED_SUBRESOURCE mapped;
        var hr = d3d.Context->Map((ID3D11Resource*)staging[slot], 0, D3D11_MAP.D3D11_MAP_READ, (uint)D3D11_MAP_FLAG.D3D11_MAP_FLAG_DO_NOT_WAIT, &mapped);
        if (hr == DXGI.DXGI_ERROR_WAS_STILL_DRAWING)
        {
            data = null;
            rowPitch = 0;
            return false;
        }
        Marshal.ThrowExceptionForHR(hr);
        data = (byte*)mapped.pData;
        rowPitch = (int)mapped.RowPitch;
        return true;
    }

    public void Unmap(int slot) => d3d.Context->Unmap((ID3D11Resource*)staging[slot], 0);

    private void EnsureTargets(int width, int height)
    {
        if (target is not null && Width == width && Height == height) return;
        ReleaseTargets();
        var desc = new D3D11_TEXTURE2D_DESC
        {
            Width = (uint)width,
            Height = (uint)height,
            MipLevels = 1,
            ArraySize = 1,
            Format = DXGI_FORMAT.DXGI_FORMAT_B8G8R8A8_UNORM,
            SampleDesc = new DXGI_SAMPLE_DESC(1, 0),
            Usage = D3D11_USAGE.D3D11_USAGE_DEFAULT,
            BindFlags = (uint)D3D11_BIND_FLAG.D3D11_BIND_RENDER_TARGET,
        };
        ID3D11Texture2D* t;
        Marshal.ThrowExceptionForHR(d3d.Device->CreateTexture2D(&desc, null, &t));
        target = t;
        ID3D11RenderTargetView* view;
        Marshal.ThrowExceptionForHR(d3d.Device->CreateRenderTargetView((ID3D11Resource*)target, null, &view));
        rtv = view;

        desc.Usage = D3D11_USAGE.D3D11_USAGE_STAGING;
        desc.BindFlags = 0;
        desc.CPUAccessFlags = (uint)D3D11_CPU_ACCESS_FLAG.D3D11_CPU_ACCESS_READ;
        for (var i = 0; i < RingSize; i++)
        {
            ID3D11Texture2D* st;
            Marshal.ThrowExceptionForHR(d3d.Device->CreateTexture2D(&desc, null, &st));
            staging[i] = st;
        }
        Width = width;
        Height = height;
    }

    private void ReleaseTargets()
    {
        if (rtv is not null) { rtv->Release(); rtv = null; }
        if (target is not null) { target->Release(); target = null; }
        for (var i = 0; i < RingSize; i++)
            if (staging[i] is not null) { staging[i]->Release(); staging[i] = null; }
        Width = Height = 0;
    }

    private static Blob Compile(string entry, string profile)
    {
        var source = Encoding.ASCII.GetBytes(Shader);
        var entryBytes = Encoding.ASCII.GetBytes(entry + "\0");
        var profileBytes = Encoding.ASCII.GetBytes(profile + "\0");
        ID3DBlob* code;
        ID3DBlob* errors;
        int hr;
        fixed (byte* src = source)
        fixed (byte* e = entryBytes)
        fixed (byte* p = profileBytes)
            hr = D3DCompile(src, (nuint)source.Length, null, null, null, (sbyte*)e, (sbyte*)p, D3DCOMPILE.D3DCOMPILE_OPTIMIZATION_LEVEL3, 0, &code, &errors);
        if (hr < 0)
        {
            var message = errors is null ? $"0x{hr:X8}" : Marshal.PtrToStringAnsi((nint)errors->GetBufferPointer()) ?? "";
            if (errors is not null) errors->Release();
            throw new InvalidOperationException($"Scaler shader {entry} failed to compile: {message}");
        }
        if (errors is not null) errors->Release();
        return new Blob(code);
    }

    private readonly struct Blob(ID3DBlob* blob) : IDisposable
    {
        public void* Pointer => blob->GetBufferPointer();
        public nuint Size => blob->GetBufferSize();
        public void Dispose() => blob->Release();
    }

    public void Dispose()
    {
        ReleaseTargets();
        if (sampler is not null) { sampler->Release(); sampler = null; }
        if (constants is not null) { constants->Release(); constants = null; }
        if (ps is not null) { ps->Release(); ps = null; }
        if (vs is not null) { vs->Release(); vs = null; }
    }
}
