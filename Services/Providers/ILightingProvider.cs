using KromNod.Models;

namespace KromNod.Services.Providers;

public interface ILightingProvider : IDisposable
{
    string ProviderKey { get; }
    bool HandlesProtocol(string protocol);
    bool IsConnected(UniversalLightDevice device);
    Task<bool> SendColorAsync(UniversalLightDevice device, int r, int g, int b, bool force = false);
    Task<bool> SendPowerAsync(UniversalLightDevice device, bool on);
    /// <summary>Cihazın kendi kısması (%). Renk 8 bitin tamamını kullanır, kısık ışıkta ton kaybolmaz.</summary>
    Task<bool> SendBrightnessAsync(UniversalLightDevice device, int percent) => Task.FromResult(true);
}
