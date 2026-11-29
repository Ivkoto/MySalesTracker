using Microsoft.JSInterop;

namespace MySalesTracker.Web.State;

public sealed record DeviceLocation(double Latitude, double Longitude, string? Error, string? City = null);

public enum InitialLocationSource
{
    AlreadyComplete,
    Device,
    SavedCity,
    Default
}

public sealed record InitialLocation(
    InitialLocationSource Source,
    DeviceLocation? Device = null,
    string? SavedCity = null);

// Per-session startup location choice shared by the home card and the forecast page:
// device location, then the last city searched in this browser, then the Sofia default.
public sealed class WeatherLocationStartup(WeatherState state, IJSRuntime js)
{
    Task<DeviceLocation>? pendingDeviceLookup;

    public bool IsComplete => state.LocationAttempted;

    public void MarkComplete() => state.LocationAttempted = true;

    // Cached so a page opened while the browser prompt is still running waits for the same request.
    public Task<DeviceLocation> GetDeviceLocationAsync()
        => pendingDeviceLookup ??= js.InvokeAsync<DeviceLocation>("weatherLocation.getCurrent").AsTask();

    public async Task<InitialLocation> ResolveAsync()
    {
        if (IsComplete) return new(InitialLocationSource.AlreadyComplete);

        DeviceLocation? device = null;
        try
        {
            device = await GetDeviceLocationAsync();
        }
        catch (JSException)
        { }
        catch (OperationCanceledException)
        { }

        if (IsComplete)
        {
            // Another page finished the setup while this one waited for the shared lookup.
            return new(InitialLocationSource.AlreadyComplete);
        }

        if (device is { Error: null } && !string.IsNullOrWhiteSpace(device.City))
            return new(InitialLocationSource.Device, device);

        var savedCity = (await GetSavedCityAsync())?.Trim();

        // Keep the saved-city source even when Home already put it in state: the forecast page
        // still needs to know it can fall back to Sofia if that city cannot be resolved.
        return string.IsNullOrWhiteSpace(savedCity)
            ? new(InitialLocationSource.Default)
            : new(InitialLocationSource.SavedCity, SavedCity: savedCity);
    }

    // Applies the resolved choice and drops any forecast cached for a different location.
    public bool Apply(InitialLocation location)
    {
        switch (location.Source)
        {
            case InitialLocationSource.Device:
                var deviceCity = location.Device!.City!.Trim();
                var deviceCoordinates = new WeatherState.Coordinates( location.Device.Latitude, location.Device.Longitude);
                var deviceChanged = state.City != deviceCity || state.CurrentLocation != deviceCoordinates;
                state.CurrentLocation = deviceCoordinates;
                state.City = deviceCity;
                if (deviceChanged)
                {
                    state.Store(null);
                }
                return true;

            case InitialLocationSource.SavedCity:
                var savedCityChanged = state.City != location.SavedCity || state.CurrentLocation is not null;
                state.CurrentLocation = null;
                state.City = location.SavedCity!;
                if (savedCityChanged)
                {
                    state.Store(null);
                }
                return true;

            default:
                return false;
        }
    }

    public void UseDefaultCity()
    {
        state.CurrentLocation = null;
        state.City = WeatherState.DefaultCity;
        state.Store(null);
    }

    public async Task<string?> GetSavedCityAsync()
    {
        try
        {
            return await js.InvokeAsync<string?>("weatherLocation.getSavedCity");
        }
        catch (JSException)
        {
            return null;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
    }

    public async Task RememberCityAsync(string city)
    {
        try
        {
            await js.InvokeVoidAsync("weatherLocation.saveCity", city);
        }
        catch (JSException)
        { }
        catch (OperationCanceledException)
        { }
    }
}
