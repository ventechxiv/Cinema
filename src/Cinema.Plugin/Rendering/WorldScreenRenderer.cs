using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using Cinema.Shared.Screens;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;
using static TerraFX.Interop.DirectX.DirectX;
using Win32 = TerraFX.Interop.Windows.Windows;

namespace Cinema.Plugin.Rendering;

/// <summary>
/// Draws world screens into the game's back buffer on the render thread (inside UiBuilder.Draw,
/// before Dalamud renders ImGui, so plugin windows stay on top). Independent implementation of
/// the technique described in docs/RESEARCH.md.
/// <para>The game's pipeline state is never disturbed: all drawing happens inside our own
/// <c>ID3DDeviceContextState</c> (SwapDeviceContextState), which swaps the whole state in and out.</para>
/// <para>Occlusion: the pixel shader compares its depth with the game's scene depth and discards
/// hidden pixels; it also discards pixels under visible game UI windows. Back faces are dark grey.</para>
/// All resources are created once; the back buffer and its view are taken and released every frame.
/// </summary>
internal sealed unsafe class WorldScreenRenderer : IDisposable
{
    private const int MaxMasks = GameView.MaxMasks;

    private const string Shader = """
        Texture2D videoTex : register(t0);
        Texture2D<float> sceneDepth : register(t1);
        SamplerState samp : register(s0);

        cbuffer Frame : register(b0)
        {
            row_major float4x4 viewProj;
            float4 corners[4];   // world TL, TR, BR, BL
            float4 depthParams;  // x: enabled, y: tolerance fraction, zw: back-buffer px -> depth texel scale
            float4 misc;         // x: opacity, y: debug tint, z: mask count, w: has video
            float4 cameraPos;    // xyz: camera position in the world, w: 1 = reversed Z
            float4 masks[64];    // x0 y0 x1 y1 in pixels
        };

        // tolPos: the same point moved towards the camera by the depth allowance (front faces only).
        struct VSOut { float4 pos : SV_Position; float2 uv : TEXCOORD0; float4 tolPos : TEXCOORD1; };

        static const float MinDepthTolerance = 0.10; // game units (about 10 cm)


        VSOut VS(uint id : SV_VertexID)
        {
            // Triangle strip TL, TR, BL, BR.
            static const uint order[4] = { 0, 1, 3, 2 };
            static const float2 uvs[4] = { float2(0, 0), float2(1, 0), float2(1, 1), float2(0, 1) };
            uint c = order[id];
            VSOut o;
            float3 w = corners[c].xyz;
            o.pos = mul(float4(w, 1), viewProj);
            o.uv = uvs[c];
            float3 toCam = cameraPos.xyz - w;
            float dist = max(length(toCam), 1e-3);
            float allowance = min(MinDepthTolerance + dist * depthParams.y, dist * 0.5);
            o.tolPos = mul(float4(w + toCam / dist * allowance, 1), viewProj);
            return o;
        }

        float4 PS(VSOut i, bool front : SV_IsFrontFace) : SV_Target
        {
            float2 p = i.pos.xy;
            uint maskCount = (uint)misc.z;
            for (uint k = 0; k < maskCount; k++)
            {
                float4 r = masks[k];
                if (p.x >= r.x && p.y >= r.y && p.x < r.z && p.y < r.w) discard;
            }
            if (depthParams.x > 0.5)
            {
                float scene = sceneDepth.Load(int3(int2(p * depthParams.zw), 0));
                // Front faces are tested as if slightly closer to the camera (the allowance), so the wall
                // a screen is mounted on never hides it, even when the depth buffer and the camera are a
                // frame apart while turning. Back faces get no allowance: from behind, that wall really
                // is in front. Only raw depth from our own matrix is compared (no assumptions about the
                // game's depth encoding beyond its direction).
                float self = (front && i.tolPos.w > 1e-4) ? i.tolPos.z / i.tolPos.w : i.pos.z;
                bool hidden = cameraPos.w > 0.5 ? scene > self : scene < self;
                if (hidden)
                {
                    if (misc.y > 0.5) return float4(1, 0, 0, 0.35);
                    discard;
                }
            }
            if (!front) return float4(0.10, 0.10, 0.12, misc.x);
            if (misc.w < 0.5) return float4(0.04, 0.04, 0.05, misc.x);
            return float4(videoTex.Sample(samp, i.uv).rgb, misc.x);
        }
        """;

    [StructLayout(LayoutKind.Sequential)]
    private struct FrameConstants
    {
        public Matrix4x4 ViewProj;
        public Vector4 C0, C1, C2, C3;
        public Vector4 DepthParams;
        public Vector4 Misc;
        public Vector4 CameraPos;
        public fixed float Masks[MaxMasks * 4];
    }

    private readonly ID3D11Device* device;
    private ID3D11DeviceContext1* context;
    private ID3DDeviceContextState* state;
    private ID3D11VertexShader* vs;
    private ID3D11PixelShader* ps;
    private ID3D11Buffer* constants;
    private ID3D11SamplerState* sampler;
    private ID3D11BlendState* blend;
    private ID3D11RasterizerState* raster;
    private ID3D11Texture2D* backBuffer;
    private ID3D11RenderTargetView* rtv;
    private uint backBufferWidth, backBufferHeight;

    public string? Error { get; private set; }
    public bool Ready => Error is null && state is not null;
    public int ScreensDrawn { get; private set; }

    /// <summary>Tint occluded pixels red instead of hiding them (for checking depth alignment).</summary>
    public bool DebugDepth { get; set; }

    /// <summary>Extra allowance, as a fraction of the distance to the camera, before scene depth hides a screen pixel.</summary>
    public const float DepthToleranceFraction = 0.03f;

    public WorldScreenRenderer(nint deviceHandle)
    {
        device = (ID3D11Device*)deviceHandle;
        device->AddRef();
        try
        {
            Initialize();
        }
        catch (Exception ex)
        {
            Error = ex.Message;
        }
    }

    private void Initialize()
    {
        ID3D11DeviceContext* ctx;
        device->GetImmediateContext(&ctx);
        ID3D11DeviceContext1* ctx1;
        var hr = ctx->QueryInterface(Win32.__uuidof<ID3D11DeviceContext1>(), (void**)&ctx1);
        ctx->Release();
        Check(hr, "The game's graphics device has no D3D11.1 context");
        context = ctx1;

        ID3D11Device1* device1;
        Check(device->QueryInterface(Win32.__uuidof<ID3D11Device1>(), (void**)&device1), "No D3D11.1 device");
        try
        {
            var level = device->GetFeatureLevel();
            var flags = (device->GetCreationFlags() & (uint)D3D11_CREATE_DEVICE_FLAG.D3D11_CREATE_DEVICE_SINGLETHREADED) != 0
                ? (uint)D3D11_1_CREATE_DEVICE_CONTEXT_STATE_FLAG.D3D11_1_CREATE_DEVICE_CONTEXT_STATE_SINGLETHREADED
                : 0u;

            ID3DDeviceContextState* s;
            Check(device1->CreateDeviceContextState(flags, &level, 1, D3D11.D3D11_SDK_VERSION, Win32.__uuidof<ID3D11Device>(), null, &s), "Could not create a device context state");
            state = s;
        }
        finally
        {
            device1->Release();
        }

        using var vsBlob = Compile("VS", "vs_4_0");
        using var psBlob = Compile("PS", "ps_4_0");
        ID3D11VertexShader* v;
        Check(device->CreateVertexShader(vsBlob.Pointer, vsBlob.Size, null, &v), "Vertex shader");
        vs = v;
        ID3D11PixelShader* p;
        Check(device->CreatePixelShader(psBlob.Pointer, psBlob.Size, null, &p), "Pixel shader");
        ps = p;

        var cbDesc = new D3D11_BUFFER_DESC
        {
            ByteWidth = (uint)((sizeof(FrameConstants) + 15) & ~15),
            Usage = D3D11_USAGE.D3D11_USAGE_DYNAMIC,
            BindFlags = (uint)D3D11_BIND_FLAG.D3D11_BIND_CONSTANT_BUFFER,
            CPUAccessFlags = (uint)D3D11_CPU_ACCESS_FLAG.D3D11_CPU_ACCESS_WRITE,
        };
        ID3D11Buffer* cb;
        Check(device->CreateBuffer(&cbDesc, null, &cb), "Constant buffer");
        constants = cb;

        var samplerDesc = new D3D11_SAMPLER_DESC
        {
            Filter = D3D11_FILTER.D3D11_FILTER_MIN_MAG_MIP_LINEAR,
            AddressU = D3D11_TEXTURE_ADDRESS_MODE.D3D11_TEXTURE_ADDRESS_CLAMP,
            AddressV = D3D11_TEXTURE_ADDRESS_MODE.D3D11_TEXTURE_ADDRESS_CLAMP,
            AddressW = D3D11_TEXTURE_ADDRESS_MODE.D3D11_TEXTURE_ADDRESS_CLAMP,
            MaxLOD = float.MaxValue,
        };
        ID3D11SamplerState* smp;
        Check(device->CreateSamplerState(&samplerDesc, &smp), "Sampler");
        sampler = smp;

        var blendDesc = new D3D11_BLEND_DESC();
        blendDesc.RenderTarget[0].BlendEnable = true;
        blendDesc.RenderTarget[0].SrcBlend = D3D11_BLEND.D3D11_BLEND_SRC_ALPHA;
        blendDesc.RenderTarget[0].DestBlend = D3D11_BLEND.D3D11_BLEND_INV_SRC_ALPHA;
        blendDesc.RenderTarget[0].BlendOp = D3D11_BLEND_OP.D3D11_BLEND_OP_ADD;
        blendDesc.RenderTarget[0].SrcBlendAlpha = D3D11_BLEND.D3D11_BLEND_ZERO;
        blendDesc.RenderTarget[0].DestBlendAlpha = D3D11_BLEND.D3D11_BLEND_ONE;
        blendDesc.RenderTarget[0].BlendOpAlpha = D3D11_BLEND_OP.D3D11_BLEND_OP_ADD;
        blendDesc.RenderTarget[0].RenderTargetWriteMask = (byte)D3D11_COLOR_WRITE_ENABLE.D3D11_COLOR_WRITE_ENABLE_ALL;
        ID3D11BlendState* b;
        Check(device->CreateBlendState(&blendDesc, &b), "Blend state");
        blend = b;

        var rasterDesc = new D3D11_RASTERIZER_DESC
        {
            FillMode = D3D11_FILL_MODE.D3D11_FILL_SOLID,
            CullMode = D3D11_CULL_MODE.D3D11_CULL_NONE,
            DepthClipEnable = true,
        };
        ID3D11RasterizerState* r;
        Check(device->CreateRasterizerState(&rasterDesc, &r), "Rasterizer state");
        raster = r;
    }

    /// <summary>
    /// Draws the visible screens. <paramref name="videoSrv"/> is the preview texture (0 = no picture:
    /// screens show as dark panels). Never throws: failures are reported through <see cref="Error"/>.
    /// </summary>
    public void Render(in FrameView view, IReadOnlyList<ScreenPlacement> screens, nint videoSrv, float aspect, float opacity)
    {
        ScreensDrawn = 0;
        if (!Ready || screens.Count == 0) return;

        ID3DDeviceContextState* previous = null;
        context->SwapDeviceContextState(state, &previous);
        try
        {
            if (!AcquireBackBuffer()) return;
            DrawAll(view, screens, videoSrv, aspect, opacity);
        }
        catch (Exception ex)
        {
            Error = "World screens stopped: " + ex.Message;
        }
        finally
        {
            // Our saved state would otherwise keep the back buffer and the game's depth texture bound (and alive).
            UnbindAll();
            // Never keep the back buffer past this frame: DXGI ResizeBuffers fails while anyone holds it.
            ReleaseBackBuffer();
            // Restores every piece of the game's/Dalamud's pipeline state exactly as it was.
            context->SwapDeviceContextState(previous, null);
            if (previous is not null) previous->Release();
        }
    }

    private void DrawAll(in FrameView view, IReadOnlyList<ScreenPlacement> screens, nint videoSrv, float aspect, float opacity)
    {
        var target = rtv;
        context->OMSetRenderTargets(1, &target, null);
        var viewport = new D3D11_VIEWPORT(0, 0, backBufferWidth, backBufferHeight, 0, 1);
        context->RSSetViewports(1, &viewport);
        context->RSSetState(raster);
        var blendFactor = stackalloc float[4];
        context->OMSetBlendState(blend, blendFactor, 0xFFFFFFFF);
        context->IASetPrimitiveTopology(D3D_PRIMITIVE_TOPOLOGY.D3D11_PRIMITIVE_TOPOLOGY_TRIANGLESTRIP);
        context->IASetInputLayout(null);
        context->VSSetShader(vs, null, 0);
        context->PSSetShader(ps, null, 0);
        var cb = constants;
        context->VSSetConstantBuffers(0, 1, &cb);
        context->PSSetConstantBuffers(0, 1, &cb);
        var smp = sampler;
        context->PSSetSamplers(0, 1, &smp);
        var srvs = stackalloc ID3D11ShaderResourceView*[2];
        srvs[0] = (ID3D11ShaderResourceView*)videoSrv;
        srvs[1] = (ID3D11ShaderResourceView*)view.DepthSrv;
        context->PSSetShaderResources(0, 2, srvs);

        foreach (var screen in screens)
        {
            if (!screen.Visible) continue;
            var corners = ScreenMath.Corners(screen, aspect);
            var data = new FrameConstants
            {
                ViewProj = view.ViewProjection,
                C0 = new Vector4(corners[0], 1),
                C1 = new Vector4(corners[1], 1),
                C2 = new Vector4(corners[2], 1),
                C3 = new Vector4(corners[3], 1),
                DepthParams = new Vector4(view.DepthSrv != 0 ? 1 : 0, DepthToleranceFraction, view.DepthScale.X, view.DepthScale.Y),
                CameraPos = new Vector4(view.CameraPosition, view.ReversedZ ? 1 : 0),
                Misc = new Vector4(Math.Clamp(opacity, 0.05f, 1f), DebugDepth ? 1 : 0, Math.Min(view.UiMasks.Count, MaxMasks), videoSrv != 0 ? 1 : 0),
            };
            for (var i = 0; i < Math.Min(view.UiMasks.Count, MaxMasks); i++)
            {
                var m = view.UiMasks[i];
                data.Masks[i * 4] = m.X;
                data.Masks[i * 4 + 1] = m.Y;
                data.Masks[i * 4 + 2] = m.Z;
                data.Masks[i * 4 + 3] = m.W;
            }

            D3D11_MAPPED_SUBRESOURCE mapped;
            if (context->Map((ID3D11Resource*)constants, 0, D3D11_MAP.D3D11_MAP_WRITE_DISCARD, 0, &mapped) < 0) return;
            *(FrameConstants*)mapped.pData = data;
            context->Unmap((ID3D11Resource*)constants, 0);
            context->Draw(4, 0);
            ScreensDrawn++;
        }
    }

    /// <summary>Takes the current back buffer and a render-target view for this frame only.</summary>
    private bool AcquireBackBuffer()
    {
        var swapChain = FFXIVClientStructs.FFXIV.Client.Graphics.Kernel.Device.Instance()->SwapChain;
        if (swapChain is null || swapChain->DXGISwapChain is null) return false;
        var dxgi = (IDXGISwapChain*)swapChain->DXGISwapChain;
        ID3D11Texture2D* buffer;
        if (dxgi->GetBuffer(0, Win32.__uuidof<ID3D11Texture2D>(), (void**)&buffer) < 0) return false;
        backBuffer = buffer;
        D3D11_TEXTURE2D_DESC desc;
        buffer->GetDesc(&desc);
        backBufferWidth = desc.Width;
        backBufferHeight = desc.Height;
        var rtvDesc = new D3D11_RENDER_TARGET_VIEW_DESC
        {
            Format = Typed(desc.Format),
            ViewDimension = D3D11_RTV_DIMENSION.D3D11_RTV_DIMENSION_TEXTURE2D,
        };
        ID3D11RenderTargetView* view2;
        if (device->CreateRenderTargetView((ID3D11Resource*)buffer, &rtvDesc, &view2) < 0)
        {
            Error = $"Could not draw into the game's back buffer (format {desc.Format}).";
            ReleaseBackBuffer();
            return false;
        }
        rtv = view2;
        return true;
    }

    private static DXGI_FORMAT Typed(DXGI_FORMAT f) => f switch
    {
        DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_TYPELESS => DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM,
        DXGI_FORMAT.DXGI_FORMAT_B8G8R8A8_TYPELESS => DXGI_FORMAT.DXGI_FORMAT_B8G8R8A8_UNORM,
        DXGI_FORMAT.DXGI_FORMAT_R10G10B10A2_TYPELESS => DXGI_FORMAT.DXGI_FORMAT_R10G10B10A2_UNORM,
        DXGI_FORMAT.DXGI_FORMAT_R16G16B16A16_TYPELESS => DXGI_FORMAT.DXGI_FORMAT_R16G16B16A16_FLOAT,
        _ => f,
    };

    /// <summary>Clears our state's resource bindings. Must run while our state is swapped in.</summary>
    private void UnbindAll()
    {
        context->OMSetRenderTargets(0, null, null);
        var none = stackalloc ID3D11ShaderResourceView*[2];
        context->PSSetShaderResources(0, 2, none);
    }

    private void ReleaseBackBuffer()
    {
        if (rtv is not null) { rtv->Release(); rtv = null; }
        if (backBuffer is not null) { backBuffer->Release(); backBuffer = null; }
    }

    private Blob Compile(string entry, string profile)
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
            throw new InvalidOperationException($"Shader {entry} failed to compile: {message}");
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

    private static void Check(HRESULT hr, string what)
    {
        if (hr.FAILED) throw new InvalidOperationException($"{what} (0x{hr.Value:X8}).");
    }

    public void Dispose()
    {
        ReleaseBackBuffer();
        if (raster is not null) { raster->Release(); raster = null; }
        if (blend is not null) { blend->Release(); blend = null; }
        if (sampler is not null) { sampler->Release(); sampler = null; }
        if (constants is not null) { constants->Release(); constants = null; }
        if (ps is not null) { ps->Release(); ps = null; }
        if (vs is not null) { vs->Release(); vs = null; }
        if (state is not null) { state->Release(); state = null; }
        if (context is not null) { context->Release(); context = null; }
        device->Release();
    }
}
