using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace OpenSynapse.Windows.Lighting;

/// <summary>One GPU submission per capture worker. No desktop surface is retained across the wait.</summary>
internal sealed class DisplayGpuReadback : IDisposable
{
    // Eight samples per axis per 32x18 screen cell. Four bilinear taps per output texel
    // avoid reading every source pixel on a 4K display. Store BGRA in the staging byte order.
    private const string ShaderSource = """
        Texture2D<float4> source : register(t0);
        SamplerState bilinear : register(s0);
        RWTexture2D<unorm float4> outputPixels : register(u0);

        [numthreads(8, 8, 1)]
        void main(uint3 id : SV_DispatchThreadID)
        {
            uint w, h;
            outputPixels.GetDimensions(w, h);
            if (id.x >= w || id.y >= h) return;
            uint sw, sh;
            source.GetDimensions(sw, sh);
            if (sw == w && sh == h)
            {
                outputPixels[id.xy] = source.Load(int3(id.xy, 0)).bgra;
                return;
            }
            float2 scale = 1.0 / float2(w, h);
            float2 uv = (float2(id.xy) + 0.5) * scale;
            float2 d = scale * 0.25;
            float4 color = source.SampleLevel(bilinear, uv - d, 0)
                         + source.SampleLevel(bilinear, uv + d, 0)
                         + source.SampleLevel(bilinear, uv + float2(d.x, -d.y), 0)
                         + source.SampleLevel(bilinear, uv + float2(-d.x, d.y), 0);
            outputPixels[id.xy] = color.bgra * 0.25;
        }
        """;

    private static readonly Lazy<byte[]> Shader = new(CompileShader);
    private readonly ID3D11Device _device;
    private readonly ID3D11DeviceContext3 _context;
    private readonly ID3D11ComputeShader _shader;
    private readonly ID3D11SamplerState _sampler;
    private readonly AutoResetEvent _ready = new(false);
    private ID3D11Texture2D? _output;
    private ID3D11UnorderedAccessView? _view;
    private ID3D11Texture2D? _staging;
    private RawDisplayFrame? _frame;
    private long _submitted;
    private bool _gpuReady;

    // Takes ownership of the capture device reference, including on initialization failure.
    internal DisplayGpuReadback(ID3D11Device device)
    {
        _device = device;
        try
        {
            if (device.FeatureLevel < FeatureLevel.Level_11_0)
                throw new NotSupportedException("Ambient GPU sampling requires feature level 11.");
            using var immediate = device.ImmediateContext;
            _context = immediate.QueryInterface<ID3D11DeviceContext3>();
            using var multithread = _context.QueryInterface<ID3D11Multithread>();
            multithread.SetMultithreadProtected(true);
            // Keep the normal GPU priority: this context shares the WGC capture device.
            // Demoting it can leave the producer waiting on our copy to reuse a frame buffer.
            _shader = device.CreateComputeShader(Shader.Value);
            _sampler = device.CreateSamplerState(SamplerDescription.LinearClamp);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    internal void Submit(ID3D11Texture2D source, int width, int height)
    {
        if (_submitted != 0) throw new InvalidOperationException("A display read is still pending.");
        var started = Stopwatch.GetTimestamp();
        var size = DisplayFrameReadback.SampleSize(width, height,
            WindowsDisplayCaptureAdapter.ScreenSampleColumns * 8, WindowsDisplayCaptureAdapter.ScreenSampleRows * 8);
        if (_frame is null || _frame.Width != size.Width || _frame.Height != size.Height)
            Resize(size.Width, size.Height);

        if (!source.Description.BindFlags.HasFlag(BindFlags.ShaderResource))
            throw new NotSupportedException(
                "The display texture does not expose shader resource binding; a full-frame copy is not used.");

        using var input = _device.CreateShaderResourceView(source);
        _submitted = started;
        _gpuReady = false;
        try
        {
            _context.CSSetShader(_shader);
            _context.CSSetSampler(0, _sampler);
            _context.CSSetShaderResource(0, input);
            _context.CSSetUnorderedAccessView(0, _view!);
            _context.Dispatch((uint)(size.Width + 7) / 8, (uint)(size.Height + 7) / 8, 1);
            _context.CSUnsetShaderResource(0);
            _context.CSUnsetUnorderedAccessView(0);
            _context.CSUnsetSampler(0);
            _context.CSSetShader(null);
            _context.CopyResource(_staging!, _output!);
            _context.Flush1(ContextType.All, _ready);
        }
        catch
        {
            _submitted = 0;
            throw;
        }
    }

    internal async ValueTask WaitForGpuAsync(CancellationToken cancellationToken)
    {
        if (_submitted == 0) throw new InvalidOperationException("No display read is pending.");
        if (_gpuReady) return;
        await WaitForGpuAsync(_ready, cancellationToken).ConfigureAwait(false);
        _gpuReady = true;
    }

    internal async ValueTask<RawDisplayFrame> FinishReadback(CancellationToken cancellationToken)
    {
        if (_submitted == 0) throw new InvalidOperationException("No display read is pending.");
        if (!_gpuReady) throw new InvalidOperationException("The GPU display read has not completed.");
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var result = _context.Map(_staging!, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.DoNotWait, out var mapped);
            if (result.Code == Vortice.DXGI.ResultCode.WasStillDrawing.Code)
            {
                if (Stopwatch.GetElapsedTime(_submitted).TotalSeconds >= 5)
                    throw new AmbientCaptureException(AmbientCaptureFailure.CaptureFailed, "Display texture is still busy.");
                await Task.Delay(8, cancellationToken).ConfigureAwait(false);
                continue;
            }
            result.CheckError();
            var frame = _frame!;
            try
            {
                var pitch = checked((int)mapped.RowPitch);
                if (pitch == frame.Stride)
                    Marshal.Copy(mapped.DataPointer, frame.Bgra, 0, frame.Bgra.Length);
                else
                    for (var row = 0; row < frame.Height; row++)
                        Marshal.Copy(mapped.DataPointer + row * pitch, frame.Bgra, row * frame.Stride, frame.Stride);
            }
            finally
            {
                _context.Unmap(_staging!, 0);
            }
            var duration = Stopwatch.GetElapsedTime(_submitted);
            _submitted = 0;
            _gpuReady = false;
            return frame with { ReadbackDuration = duration };
        }
    }

    internal async ValueTask<RawDisplayFrame> CompleteAsync(CancellationToken cancellationToken)
    {
        await WaitForGpuAsync(cancellationToken).ConfigureAwait(false);
        return await FinishReadback(cancellationToken).ConfigureAwait(false);
    }

    internal static async ValueTask WaitForGpuAsync(WaitHandle ready, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (ready.WaitOne(0)) return;
        var completed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var wait = ThreadPool.RegisterWaitForSingleObject(ready,
            static (state, expired) => ((TaskCompletionSource<bool>)state!).TrySetResult(!expired),
            completed, TimeSpan.FromSeconds(5), executeOnlyOnce: true);
        try
        {
            if (!await completed.Task.WaitAsync(cancellationToken).ConfigureAwait(false))
                throw new AmbientCaptureException(AmbientCaptureFailure.CaptureFailed, "Display GPU readback timed out.");
        }
        finally
        {
            wait.Unregister(null);
        }
    }

    private void Resize(int width, int height)
    {
        _view?.Dispose();
        _output?.Dispose();
        _staging?.Dispose();
        var desc = new Texture2DDescription(Format.R8G8B8A8_UNorm, (uint)width, (uint)height,
            mipLevels: 1, bindFlags: BindFlags.UnorderedAccess);
        _output = _device.CreateTexture2D(desc);
        _view = _device.CreateUnorderedAccessView(_output);
        desc.BindFlags = BindFlags.None;
        desc.Usage = ResourceUsage.Staging;
        desc.CPUAccessFlags = CpuAccessFlags.Read;
        _staging = _device.CreateTexture2D(desc);
        _frame = new RawDisplayFrame(new byte[width * height * 4], width, height, width * 4);
    }

    public void Dispose()
    {
        _view?.Dispose();
        _output?.Dispose();
        _staging?.Dispose();
        _sampler?.Dispose();
        _shader?.Dispose();
        _context?.Dispose();
        _device.Dispose();
        _ready.Dispose();
    }

    private static byte[] CompileShader()
    {
        var source = Encoding.UTF8.GetBytes(ShaderSource);
        var status = D3DCompile(source, (nuint)source.Length, null, 0, 0, "main", "cs_5_0", 0, 0,
            out var code, out var error);
        using var diagnostics = error != 0 ? new Blob(error) : null;
        if (status < 0)
        {
            using var failed = code != 0 ? new Blob(code) : null;
            throw new NotSupportedException(diagnostics?.AsString() ?? $"D3DCompile failed: {status:X8}.");
        }
        using var compiled = new Blob(code);
        return compiled.AsBytes();
    }

    [DllImport("d3dcompiler_47.dll", ExactSpelling = true, CharSet = CharSet.Ansi)]
    private static extern int D3DCompile(byte[] source, nuint length, string? name, nint defines,
        nint include, string entryPoint, string target, uint flags1, uint flags2, out nint code, out nint errors);
}
