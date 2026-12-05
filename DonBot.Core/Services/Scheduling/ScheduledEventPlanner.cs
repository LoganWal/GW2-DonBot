using DonBot.Core.Models.Entities;
using DonBot.Core.Models.Scheduling;

namespace DonBot.Core.Services.Scheduling;

public static class ScheduledEventPlanner
{
    public static ScheduledEvent BuildEvent(long guildId, ScheduledEventWriteRequest request)
    {
        var scheduledEvent = new ScheduledEvent
        {
            GuildId = guildId
        };
        ApplyForCreate(scheduledEvent, request);
        return scheduledEvent;
    }

    public static void ApplyForCreate(ScheduledEvent scheduledEvent, ScheduledEventWriteRequest request)
    {
        Apply(scheduledEvent, request, ScheduledEventResponseOptions.SerializeForEventType(
            request.EventType,
            request.ResponseOptions));
    }

    public static void ApplyForUpdate(ScheduledEvent scheduledEvent, ScheduledEventWriteRequest request)
    {
        var intervalChange = request.RepeatIntervalDays - scheduledEvent.RepeatIntervalDays;
        var existingTiming = request.UtcEventTime == scheduledEvent.UtcEventTime
            && request.Day == scheduledEvent.Day
            && request.Hour == scheduledEvent.Hour;
        if (request.UtcPostTime is null && existingTiming)
        {
            request = request with { UtcPostTime = scheduledEvent.UtcPostTime };
        }

        if (intervalChange != 0
            && scheduledEvent.PostedEventTime.HasValue
            && existingTiming
            && (request.UtcPostTime is null || request.UtcPostTime == ScheduledEventRecurrence.GetPostTime(scheduledEvent)))
        {
            request = request with
            {
                UtcEventTime = request.UtcEventTime.AddDays(intervalChange),
                UtcPostTime = request.UtcPostTime?.AddDays(intervalChange),
                Day = (short)((request.Day + intervalChange % 7 + 7) % 7)
            };
        }

        Apply(scheduledEvent, request, ResolveResponseOptionsJsonForUpdate(scheduledEvent, request));
    }

    public static string ResolveResponseOptionsJsonForUpdate(
        ScheduledEvent existing,
        ScheduledEventWriteRequest request)
    {
        if (!ScheduledEventResponseOptions.IsSignupEvent(request.EventType))
        {
            return string.Empty;
        }

        if (request.ResponseOptions is not null)
        {
            return ScheduledEventResponseOptions.SerializeForEventType(request.EventType, request.ResponseOptions);
        }

        if (ScheduledEventResponseOptions.IsSignupEvent(existing.EventType))
        {
            var existingOptions = ScheduledEventResponseOptions.ForEvent(
                existing.EventType,
                existing.ResponseOptionsJson);
            return ScheduledEventResponseOptions.Serialize(existingOptions);
        }

        return ScheduledEventResponseOptions.SerializeForEventType(request.EventType, null);
    }

    private static void Apply(
        ScheduledEvent scheduledEvent,
        ScheduledEventWriteRequest request,
        string responseOptionsJson)
    {
        scheduledEvent.EventType = request.EventType;
        scheduledEvent.ChannelId = request.ChannelId;
        scheduledEvent.Day = request.UtcPostTime is { } postTime ? (short)postTime.DayOfWeek : request.Day;
        scheduledEvent.Hour = (short)(request.UtcPostTime?.Hour ?? request.Hour);
        scheduledEvent.UtcPostTime = request.UtcPostTime is { } utcPostTime
            ? DateTime.SpecifyKind(utcPostTime, DateTimeKind.Utc)
            : null;
        scheduledEvent.RepeatIntervalDays = request.RepeatIntervalDays;
        scheduledEvent.NotificationMinutesBeforeStart = request.NotificationMinutesBeforeStart;
        scheduledEvent.Message = (request.Message ?? string.Empty).Trim();
        scheduledEvent.ResponseOptionsJson = responseOptionsJson;
        scheduledEvent.UtcEventTime = DateTime.SpecifyKind(request.UtcEventTime, DateTimeKind.Utc);
    }
}
