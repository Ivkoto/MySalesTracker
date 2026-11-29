using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.RenderTree;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.JSInterop;
using MySalesTracker.Application.Interfaces;
using MySalesTracker.Application.Services;
using MySalesTracker.Domain.Entities;
using MySalesTracker.Web.Components.Pages;
using EventDay = MySalesTracker.Domain.Entities.EventDay;

namespace MySalesTracker.Tests;

public sealed class EventsPageTests
{
    [Fact]
    public async Task OpeningEventsInOneTab_RestoresSelectionUntilCardIsClosed()
    {
        var storage = new TabStorage();
        await using var services = CreateServices(storage);
        await using var renderer = new EventsRenderer(services);

        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var page = await renderer.OpenAsync();
            Assert.Equal([false, false, false], renderer.Expanded(page));

            await renderer.ToggleAsync(page, 1);
            Assert.Equal([false, true, false], renderer.Expanded(page));
            await renderer.ToggleAsync(page, 2);
            Assert.Equal([false, false, true], renderer.Expanded(page));
            Assert.Equal("3", storage.ExpandedEventId);
            renderer.Close(page);

            page = await renderer.OpenAsync();
            Assert.Equal([false, false, true], renderer.Expanded(page));
            await renderer.ToggleAsync(page, 2);
            Assert.Equal([false, false, false], renderer.Expanded(page));
            Assert.Null(storage.ExpandedEventId);
            renderer.Close(page);

            page = await renderer.OpenAsync();
            Assert.Equal([false, false, false], renderer.Expanded(page));
            renderer.Close(page);
        });
    }

    [Theory]
    [InlineData(null)]
    [InlineData("invalid")]
    [InlineData("999")]
    public async Task MissingInvalidOrUnknownStoredEvent_StartsCollapsed(string? savedId)
    {
        await using var services = CreateServices(new TabStorage(savedId));
        await using var renderer = new EventsRenderer(services);
        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var page = await renderer.OpenAsync();
            Assert.Equal([false, false, false], renderer.Expanded(page));
        });
    }

    [Fact]
    public async Task CreatingEvent_KeepsCurrentlyExpandedEvent()
    {
        var storage = new TabStorage();
        await using var services = CreateServices(storage);
        await using var renderer = new EventsRenderer(services);
        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var page = await renderer.OpenAsync();
            await renderer.ToggleAsync(page, 1);
            await renderer.CreateAsync(page);
            Assert.Equal([false, false, true, false], renderer.Expanded(page));
            Assert.Equal("2", storage.ExpandedEventId);
        });
    }

    static ServiceProvider CreateServices(TabStorage storage) => new ServiceCollection()
        .AddLogging()
        .AddSingleton(new EventService(new EventRepository(), NullLogger<EventService>.Instance))
        .AddSingleton<IJSRuntime>(storage)
        .BuildServiceProvider();

    sealed class TabStorage(string? savedId = null) : IJSRuntime
    {
        public string? ExpandedEventId { get; private set; } = savedId;

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args)
            => InvokeAsync<TValue>(identifier, CancellationToken.None, args);

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args)
        {
            Assert.Equal("events.expandedEventId", args?[0]);
            switch (identifier)
            {
                case "sessionStorage.getItem":
                    return ValueTask.FromResult((TValue)(object?)ExpandedEventId!);
                case "sessionStorage.setItem":
                    ExpandedEventId = Assert.IsType<string>(args![1]);
                    break;
                case "sessionStorage.removeItem":
                    ExpandedEventId = null;
                    break;
                default:
                    throw new NotSupportedException(identifier);
            }

            return ValueTask.FromResult(default(TValue)!);
        }
    }

    sealed class EventRepository : IEventRepository
    {
        public async Task<List<Event>> GetAllEventsAsync(CancellationToken ct)
        {
            // Simulate the first render occurring while the event query is still running.
            await Task.Yield();
            return Enumerable.Range(1, 3).Select(id => new Event
            {
                EventId = id, Name = $"Event {id}", StartDate = DateOnly.FromDateTime(DateTime.Today),
                EndDate = DateOnly.FromDateTime(DateTime.Today)
            }).ToList();
        }
        public Task<List<(string Name, DateOnly StartDate, DateOnly EndDate)>> GetExistingEventsByYearAsync(int year, CancellationToken ct)
            => Task.FromResult(new List<(string Name, DateOnly StartDate, DateOnly EndDate)>());
        public Task<Event> CreateEventAsync(Event evt, CancellationToken ct) => Task.FromResult(new Event
        {
            EventId = 4, Name = evt.Name, StartDate = evt.StartDate, EndDate = evt.EndDate, Days = evt.Days
        });
        public Task<EventDay?> GetEventDayByIdAsync(int id, CancellationToken ct) => throw new NotSupportedException();
        public Task<Event?> GetEventWithAllDataAsync(int eventId, CancellationToken ct) => throw new NotSupportedException();
        public Task<List<Event>> GetEventsWithAllDataAsync(IReadOnlyCollection<int> eventIds, CancellationToken ct) => throw new NotSupportedException();
        public Task<Event?> GetEventWithDaysOnlyAsync(int eventId, CancellationToken ct) => throw new NotSupportedException();
        public Task<List<EventDay>> GetEventDaysWithDataAsync(int eventId, IReadOnlyCollection<int> dayIds, CancellationToken ct) => throw new NotSupportedException();
        public Task<EventDay?> UpdateStartingPettyCashAsync(int eventDayId, decimal? amount, CancellationToken ct) => throw new NotSupportedException();
    }

#pragma warning disable BL0006
    sealed class EventsRenderer(IServiceProvider services) : Renderer(services, NullLoggerFactory.Instance)
    {
        public override Dispatcher Dispatcher { get; } = Dispatcher.CreateDefault();
        protected override Task UpdateDisplayAsync(in RenderBatch renderBatch) => Task.CompletedTask;
        protected override void HandleException(Exception exception) => throw exception;
        public async Task<int> OpenAsync()
        {
            var id = AssignRootComponentId(InstantiateComponent(typeof(Events)));
            await RenderRootComponentAsync(id);
            return id;
        }
        public void Close(int id) => RemoveRootComponent(id);
        public async Task CreateAsync(int id)
        {
            for (var i = 0; i < 2; i++)
            {
                var frames = Frames(id).ToArray();
                var button = Array.FindIndex(frames, frame => frame.FrameType == RenderTreeFrameType.Attribute
                    && frame.AttributeName == "class" && Equals(frame.AttributeValue, "btn btn-primary events-create-button"));
                var handler = frames.Skip(button + 1).TakeWhile(frame => frame.FrameType == RenderTreeFrameType.Attribute)
                    .Single(frame => frame.AttributeName == "onclick");
                await DispatchEventAsync(handler.AttributeEventHandlerId, null, new MouseEventArgs());
            }
        }
        public bool[] Expanded(int id) => ToggleAttributes(id)
            .Select(attributes => attributes.Any(frame => frame.AttributeName == "aria-expanded" && Convert.ToBoolean(frame.AttributeValue)))
            .ToArray();
        public Task ToggleAsync(int id, int index)
        {
            var handler = ToggleAttributes(id)[index].Single(frame => frame.AttributeName == "onclick");
            return DispatchEventAsync(handler.AttributeEventHandlerId, null, new MouseEventArgs());
        }
        List<RenderTreeFrame[]> ToggleAttributes(int id)
        {
            var frames = Frames(id).ToArray();
            var buttons = new List<RenderTreeFrame[]>();
            for (var i = 0; i < frames.Length; i++)
            {
                if (frames[i].FrameType != RenderTreeFrameType.Element || frames[i].ElementName != "button") continue;
                var attributes = frames.Skip(i + 1).TakeWhile(frame => frame.FrameType == RenderTreeFrameType.Attribute).ToArray();
                if (attributes.Any(frame => frame.AttributeName == "class" && Equals(frame.AttributeValue, "event-card-toggle")))
                    buttons.Add(attributes);
            }
            return buttons;
        }
        IEnumerable<RenderTreeFrame> Frames(int id)
        {
            var frames = GetCurrentRenderTreeFrames(id);
            return frames.Array.Take(frames.Count);
        }
    }
#pragma warning restore BL0006
}
