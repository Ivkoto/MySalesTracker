using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.RenderTree;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.JSInterop;
using MySalesTracker.Application.Interfaces;
using MySalesTracker.Domain.Models;
using MySalesTracker.Web.Components.Pages;
using MySalesTracker.Web.State;

namespace MySalesTracker.Tests;

public sealed class HomePageTests
{
    static readonly DateTime ForecastDate = TimeZoneInfo.ConvertTime(
        DateTimeOffset.UtcNow,
        TimeZoneInfo.FindSystemTimeZoneById("Europe/Sofia")).Date;

    [Fact]
    public async Task NewSession_ShowsCurrentRainAndDayTemperatures()
    {
        var state = new WeatherState();
        var weather = new WeatherServiceFake();
        await using var services = CreateServices(state, weather);
        await using var renderer = new HomeRenderer(services);

        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var page = await renderer.OpenAsync();
            var text = renderer.Text(page);

            Assert.Contains("София", text);
            Assert.Contains("Вали в момента", text);
            Assert.Contains("24°", text);
            Assert.Contains("18°", text);
            Assert.Contains("30°", text);
            Assert.Contains("5 km/h", text);
            Assert.DoesNotContain("🤞", text);
            Assert.DoesNotContain("🏄‍♀️", text);
            Assert.DoesNotContain("📋", text);
            Assert.Contains(
                "Ще се работи! Отвори събитията.",
                renderer.RootAttributeValues(page, "aria-label"));
            Assert.Equal(["events", "weather"], renderer.RootAttributeValues(page, "href"));
            Assert.Empty(weather.RequestedCities);
            Assert.Equal([(45.123456, 12.345678)], weather.RequestedCoordinates);
            Assert.Equal([1], weather.RequestedDays);
            Assert.Equal("София", state.City);
            Assert.True(state.LocationAttempted);
        });
    }

    [Fact]
    public async Task CachedForecast_ShowsNextRainWithoutAnotherRequest()
    {
        var state = new WeatherState { City = "Plovdiv" };
        state.Store(new WeatherState.Summary(
            "Пловдив",
            42.1,
            24.7,
            [new WeatherState.DaySummary(
                DateOnly.FromDateTime(ForecastDate),
                CreateHours()
                    .Select(hour => new WeatherState.HourEntry(
                        hour.Time,
                        hour.Temperature,
                        hour.WindSpeed,
                        hour.PrecipitationProbability,
                        hour.Time.Hour == 17 ? 0.8 : 0))
                    .ToList())],
            new WeatherState.CurrentCondition(ForecastDate.AddHours(10), 21.5, 0)));
        var weather = new WeatherServiceFake();
        var js = new CurrentHourJsFake
        {
            DeviceResult = new DeviceLocation(0, 0, "denied"),
            SavedCity = "Plovdiv"
        };
        await using var services = CreateServices(state, weather, js);
        await using var renderer = new HomeRenderer(services);

        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var page = await renderer.OpenAsync();
            var text = renderer.Text(page);

            Assert.Contains("Пловдив", text);
            Assert.Contains("Дъжд около 17:00", text);
            Assert.Contains("21,5°", text);
            Assert.DoesNotContain("Вали в момента", text);
            Assert.Empty(weather.RequestedCities);
            Assert.Empty(weather.RequestedDays);
        });
    }

    [Fact]
    public async Task SuccessfulForecast_IsReusedAfterHomeNavigation()
    {
        var state = new WeatherState();
        var weather = new WeatherServiceFake();
        await using var services = CreateServices(state, weather);
        await using var renderer = new HomeRenderer(services);

        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var page = await renderer.OpenAsync();
            renderer.Close(page);
            var returnedPage = await renderer.OpenAsync();

            Assert.Contains("София", renderer.Text(returnedPage));
            Assert.Empty(weather.RequestedCities);
            Assert.Equal([(45.123456, 12.345678)], weather.RequestedCoordinates);
            Assert.Equal([1], weather.RequestedDays);
            Assert.NotNull(state.LastSummary);
            Assert.Single(state.LastSummary.Days);
        });
    }

    [Fact]
    public async Task ExpiredForecast_IsRefreshed()
    {
        var state = new WeatherState { City = "Plovdiv" };
        state.Store(new WeatherState.Summary(
            "Пловдив",
            42.1,
            24.7,
            [new WeatherState.DaySummary(
                new DateOnly(2026, 9, 11),
                CreateHours()
                    .Select(hour => new WeatherState.HourEntry(
                        hour.Time,
                        hour.Temperature,
                        hour.WindSpeed,
                        hour.PrecipitationProbability,
                        hour.Precipitation))
                    .ToList())],
            new WeatherState.CurrentCondition(new DateTime(2026, 9, 11, 10, 0, 0), 20, 0))
        {
            CachedAtUtc = DateTimeOffset.UtcNow.AddHours(-1)
        });
        var weather = new WeatherServiceFake();
        var js = new CurrentHourJsFake
        {
            DeviceResult = new DeviceLocation(0, 0, "denied"),
            SavedCity = "Plovdiv"
        };
        await using var services = CreateServices(state, weather, js);
        await using var renderer = new HomeRenderer(services);

        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var page = await renderer.OpenAsync();

            Assert.Contains("София", renderer.Text(page));
            Assert.Equal(["Plovdiv"], weather.RequestedCities);
            Assert.Equal([1], weather.RequestedDays);
            Assert.Equal("София", state.LastSummary!.Name);
        });
    }

    [Fact]
    public async Task CachedCurrentConditions_AreRejectedAfterTheCityHourChanges()
    {
        var cityNow = DateTime.UtcNow;
        var previousHour = cityNow.AddHours(-1);
        var state = new WeatherState();
        state.Store(new WeatherState.Summary(
            "UTC",
            0,
            0,
            new[] { previousHour.Date, cityNow.Date }
                .Distinct()
                .Select(date => new WeatherState.DaySummary(
                    DateOnly.FromDateTime(date),
                    Enumerable.Range(0, 24)
                        .Select(hour => new WeatherState.HourEntry(
                            date.AddHours(hour),
                            20,
                            5,
                            0,
                            0))
                        .ToList()))
                .ToList(),
            new WeatherState.CurrentCondition(previousHour, 99, 1),
            "Etc/UTC"));
        var weather = new WeatherServiceFake();
        var js = new CurrentHourJsFake { DeviceResult = new DeviceLocation(0, 0, "denied") };
        await using var services = CreateServices(state, weather, js);
        await using var renderer = new HomeRenderer(services);

        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var page = await renderer.OpenAsync();
            var text = renderer.Text(page);

            Assert.DoesNotContain("Вали в момента", text);
            Assert.DoesNotContain("99°", text);
            Assert.Empty(weather.RequestedCities);
            Assert.Empty(weather.RequestedDays);
        });
    }

    [Fact]
    public async Task OpeningHome_UsesDeviceLocationAndIgnoresCachedForecast()
    {
        var state = new WeatherState();
        state.Store(new WeatherState.Summary(
            "София",
            42.7,
            23.3,
            [new WeatherState.DaySummary(
                DateOnly.FromDateTime(ForecastDate),
                CreateHours()
                    .Select(hour => new WeatherState.HourEntry(
                        hour.Time,
                        hour.Temperature,
                        hour.WindSpeed,
                        hour.PrecipitationProbability,
                        hour.Precipitation))
                    .ToList())],
            new WeatherState.CurrentCondition(ForecastDate.AddHours(10), 21.5, 0)));
        var weather = new WeatherServiceFake();
        var js = new CurrentHourJsFake { DeviceResult = new DeviceLocation(50.6326, 5.5797, null, "Liège") };
        await using var services = CreateServices(state, weather, js);
        await using var renderer = new HomeRenderer(services);

        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var page = await renderer.OpenAsync();
            var text = renderer.Text(page);

            Assert.Contains("Liège", text);
            Assert.DoesNotContain("София", text);
            Assert.Empty(weather.RequestedCities);
            Assert.Equal([(50.6326, 5.5797)], weather.RequestedCoordinates);
            Assert.Equal([1], weather.RequestedDays);
            Assert.Equal("Liège", state.City);
            Assert.Equal(new WeatherState.Coordinates(50.6326, 5.5797), state.CurrentLocation);
            Assert.True(state.LocationAttempted);
            Assert.Equal(1, js.DeviceCalls);
        });
    }

    [Fact]
    public async Task OpeningHome_DeviceDenied_UsesSavedCity()
    {
        var state = new WeatherState();
        var weather = new WeatherServiceFake();
        var js = new CurrentHourJsFake
        {
            DeviceResult = new DeviceLocation(0, 0, "denied"),
            SavedCity = "Пловдив"
        };
        await using var services = CreateServices(state, weather, js);
        await using var renderer = new HomeRenderer(services);

        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var page = await renderer.OpenAsync();

            Assert.Equal(["Пловдив"], weather.RequestedCities);
            Assert.Equal([1], weather.RequestedDays);
            Assert.Null(state.CurrentLocation);
            Assert.Equal("Пловдив", state.City);
            Assert.True(state.LocationAttempted);
            Assert.Equal(1, js.DeviceCalls);
            Assert.Equal(1, js.SavedCityReads);
        });
    }

    [Fact]
    public async Task OpeningHome_DeviceDeniedWithoutSavedCity_UsesSofia()
    {
        var state = new WeatherState();
        var weather = new WeatherServiceFake();
        var js = new CurrentHourJsFake { DeviceResult = new DeviceLocation(0, 0, "denied") };
        await using var services = CreateServices(state, weather, js);
        await using var renderer = new HomeRenderer(services);

        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var page = await renderer.OpenAsync();

            Assert.Equal(["Sofia"], weather.RequestedCities);
            Assert.Null(state.CurrentLocation);
            Assert.Equal("Sofia", state.City);
            Assert.True(state.LocationAttempted);
            Assert.Equal(1, js.DeviceCalls);
        });
    }

    static ServiceProvider CreateServices(WeatherState state, WeatherServiceFake weather, CurrentHourJsFake? js = null)
        => new ServiceCollection()
            .AddLogging()
            .AddSingleton(state)
            .AddSingleton<WeatherLocationStartup>()
            .AddSingleton<IWeatherService>(weather)
            .AddSingleton<IJSRuntime>(js ?? new CurrentHourJsFake())
            .AddSingleton<NavigationManager>(new TestNavigationManager())
            .BuildServiceProvider();

    static List<HourlyForecast> CreateHours()
        => Enumerable.Range(0, 24)
            .Select(hour => new HourlyForecast(
                ForecastDate.AddHours(hour),
                10 + hour,
                5,
                hour >= 14 ? 60 : 10,
                hour == 14 ? 0.4 : 0))
            .ToList();

    sealed class WeatherServiceFake : IWeatherService
    {
        public List<string> RequestedCities { get; } = [];
        public List<int> RequestedDays { get; } = [];
        public List<(double Lat, double Lon)> RequestedCoordinates { get; } = [];

        public Task<(double lat, double lon, string? name)?> FetchGeocode(string city, string? language = "bg")
        {
            RequestedCities.Add(city);
            return Task.FromResult<(double, double, string?)?>((42.7, 23.3, "София"));
        }

        public Task<WeatherForecast?> GetForecast(double lat, double lon, int forecastDays = 7)
        {
            RequestedDays.Add(forecastDays);
            RequestedCoordinates.Add((lat, lon));
            return Task.FromResult<WeatherForecast?>(new WeatherForecast(
                CreateHours(),
                new CurrentWeather(ForecastDate.AddHours(14), 24, 0.4),
                "Europe/Sofia"));
        }
    }

    sealed class CurrentHourJsFake : IJSRuntime
    {
        public DeviceLocation DeviceResult { get; set; } = new(45.123456, 12.345678, null, "София");
        public string? SavedCity { get; set; }
        public int DeviceCalls { get; private set; }
        public int SavedCityReads { get; private set; }

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args)
            => InvokeAsync<TValue>(identifier, CancellationToken.None, args);

        public ValueTask<TValue> InvokeAsync<TValue>(
            string identifier,
            CancellationToken cancellationToken,
            object?[]? args)
        {
            if (identifier == "weatherForecast.getCurrentHourKey")
            {
                return ValueTask.FromResult((TValue)(object)$"{ForecastDate:yyyy-MM-dd}T14");
            }

            if (identifier == "weatherLocation.getSavedCity")
            {
                SavedCityReads++;
                return ValueTask.FromResult((TValue)(object?)SavedCity!);
            }

            Assert.Equal("weatherLocation.getCurrent", identifier);
            DeviceCalls++;
            return ValueTask.FromResult((TValue)(object)DeviceResult);
        }
    }

    sealed class TestNavigationManager : NavigationManager
    {
        public TestNavigationManager() => Initialize("https://localhost/", "https://localhost/");
    }

#pragma warning disable BL0006
    sealed class HomeRenderer(IServiceProvider services) : Renderer(services, NullLoggerFactory.Instance)
    {
        public override Dispatcher Dispatcher { get; } = Dispatcher.CreateDefault();

        protected override Task UpdateDisplayAsync(in RenderBatch renderBatch) => Task.CompletedTask;
        protected override void HandleException(Exception exception)
            => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(exception).Throw();

        public async Task<int> OpenAsync()
        {
            var id = AssignRootComponentId(InstantiateComponent(typeof(Home)));
            await RenderRootComponentAsync(id);
            return id;
        }

        public void Close(int id) => RemoveRootComponent(id);

        public string Text(int id)
            => string.Join(" ", Frames(id)
                .Where(frame => frame.FrameType == RenderTreeFrameType.Text)
                .Select(frame => frame.TextContent));

        public IReadOnlyList<string> AttributeValues(int id, string name)
            => Frames(id)
                .Where(frame => frame.FrameType == RenderTreeFrameType.Attribute && frame.AttributeName == name)
                .Select(frame => frame.AttributeValue?.ToString())
                .OfType<string>()
                .ToList();

        public IReadOnlyList<string> RootAttributeValues(int id, string name)
        {
            var frames = GetCurrentRenderTreeFrames(id);
            return frames.Array
                .Take(frames.Count)
                .Where(frame => frame.FrameType == RenderTreeFrameType.Attribute && frame.AttributeName == name)
                .Select(frame => frame.AttributeValue?.ToString())
                .OfType<string>()
                .ToList();
        }

        IEnumerable<RenderTreeFrame> Frames(int id)
        {
            var frames = GetCurrentRenderTreeFrames(id);
            for (var index = 0; index < frames.Count; index++)
            {
                var frame = frames.Array[index];
                yield return frame;

                if (frame.FrameType != RenderTreeFrameType.Component)
                {
                    continue;
                }

                foreach (var childFrame in Frames(frame.ComponentId))
                {
                    yield return childFrame;
                }
            }
        }
    }
#pragma warning restore BL0006
}
