using Vortice.Direct3D11;
using Vortice.DXGI;

namespace CuiGuang.Rendering;

public sealed partial class Renderer
{
    // Display history can span several internal resolutions. Give it an
    // explicit lifetime so an internal resize does not destroy both frames.
    void ReleaseHistory()
    {
        _history?.Target.Dispose();
        _history?.Input.Dispose();
        _nextHistory?.Target.Dispose();
        _nextHistory?.Input.Dispose();
        _history = _nextHistory = null;
    }

    void EnsureHistory(int width,int height)
    {
        if (_history != null && (_history.Width!=width || _history.Height!=height)) ReleaseHistory();
        _history ??= Allocate();
        _nextHistory ??= Allocate();
        PostTarget Allocate()
        {
            using var texture = _device.CreateTexture2D(new Texture2DDescription(SceneColorFormat,
                (uint)width,(uint)height,mipLevels:1,bindFlags:BindFlags.RenderTarget|BindFlags.ShaderResource));
            var view = _device.CreateRenderTargetView(texture);
            try { return new(width,height,view,_device.CreateShaderResourceView(texture)); }
            catch { view.Dispose(); throw; }
        }
    }

    void BindPostPair(ID3D11RenderTargetView first, ID3D11RenderTargetView second)
    {
        _displayTargets[0] = first;
        _displayTargets[1] = second;
        _context.OMSetRenderTargets(_displayTargets,null);
        Array.Clear(_displayTargets);
    }

    void BindReflectionPost(ID3D11RenderTargetView view)
    {
        if (!ReflectionHistoryActive) { _context.OMSetRenderTargets(view); return; }
        _newHit ??= NewPostTarget(_width,_height,Format.R32G32_UInt);
        BindPostPair(view,_newHit.Target);
        if (_validReflection) _context.PSSetShaderResource(78,_oldHit!.Input);
    }

    void EndReflectionPost()
    {
        if (ReflectionHistoryActive)
        {
            if (_validReflection) _context.PSSetShaderResource(78,null!);
            (_oldHit,_newHit) = (_newHit,_oldHit);
        }
        _validReflection = ReflectionHistoryActive;
    }

    void BindParticleColor(ID3D11RenderTargetView view,bool linear)
    {
        if (!linear || !_displayTaa) { _context.OMSetRenderTargets(view); return; }
        _newCoverage ??= NewPostTarget(_width,_height,Format.R8_UNorm);
        if (!_wroteCoverage) _context.ClearRenderTargetView(_newCoverage.Target,new(0,0,0,0));
        BindPostPair(view,_newCoverage.Target);
        _wroteCoverage = true;
    }

    void BindReactiveCoverage()
    {
        if (_wroteCoverage) _context.PSSetShaderResource(79,_newCoverage!.Input);
        if (_hadParticles) _context.PSSetShaderResource(80,_oldCoverage!.Input);
    }

    void EndReactiveCoverage()
    {
        if (_wroteCoverage)
        {
            _context.PSSetShaderResource(79,null!);
            (_oldCoverage,_newCoverage) = (_newCoverage,_oldCoverage);
        }
        if (_hadParticles) _context.PSSetShaderResource(80,null!);
        _hadParticles = _wroteCoverage;
    }
}
