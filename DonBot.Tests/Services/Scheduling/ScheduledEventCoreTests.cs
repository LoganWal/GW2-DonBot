using DonBot.Core.Models.Entities;
using DonBot.Core.Models.Enums;
using DonBot.Core.Models.Scheduling;
using DonBot.Core.Services.Scheduling;

namespace DonBot.Tests.Services.Scheduling;

public sealed class ScheduledEventCoreTests
{
    private static readonly DateTime Now = new(2026, 3, 20, 10, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData(14, 7, 0)]
    [InlineData(3, 2, 15)]
    public void Signup_UsesExplicitPostDateAndAdvancesBothDates(short intervalDays, int leadDays, int postMinute)
    {
        var eventTime = new DateTime(2026, 12, 12, 12, 0, 0, DateTimeKind.Utc);
        var postTime = eventTime.AddDays(-leadDays).AddHours(-5).AddMinutes(postMinute);
        var request = ValidRequest(utcEventTime: eventTime) with
        {
            Day = (short)DayOfWeek.Saturday,
            Hour = 7,
            RepeatIntervalDays = intervalDays
        };
        var scheduledEvent = ScheduledEventPlanner.BuildEvent(999, request);
        var snapshot = ScheduledEventSnapshot.Capture(scheduledEvent);

        ScheduledEventPlanner.ApplyForUpdate(scheduledEvent, request with { UtcPostTime = postTime });

        Assert.False(snapshot.Matches(scheduledEvent));
        Assert.Equal(postTime, ScheduledEventRecurrence.GetNextEventTime(scheduledEvent, postTime.AddMinutes(-1)));
        Assert.True(ScheduledEventRecurrence.IsScheduledForFireTime(scheduledEvent, postTime));
        Assert.Equal(eventTime, scheduledEvent.UtcEventTime);

        ScheduledEventRecurrence.AdvanceAfterFire(scheduledEvent, scheduledEvent);

        Assert.False(ScheduledEventRecurrence.IsScheduledForFireTime(scheduledEvent, postTime.AddDays(7)));
        Assert.Equal(postTime.AddDays(intervalDays), ScheduledEventRecurrence.GetNextEventTime(scheduledEvent, postTime));
        Assert.Equal(eventTime.AddDays(intervalDays), scheduledEvent.UtcEventTime);
    }

    [Fact]
    public void ApplyForUpdate_IntervalEditMovesAnUnchangedExplicitPostDate()
    {
        var nextEventTime = Now.AddDays(7).AddHours(5);
        var nextPostTime = nextEventTime.AddHours(-5);
        var request = ValidRequest(utcEventTime: nextEventTime) with { Hour = 10, UtcPostTime = nextPostTime };
        var scheduledEvent = ScheduledEventPlanner.BuildEvent(999, request);
        scheduledEvent.PostedEventTime = nextEventTime.AddDays(-7);

        ScheduledEventPlanner.ApplyForUpdate(scheduledEvent, request with { RepeatIntervalDays = 3 });

        Assert.Equal(nextPostTime.AddDays(-4), scheduledEvent.UtcPostTime);
        Assert.Equal(nextEventTime.AddDays(-4), scheduledEvent.UtcEventTime);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(2)]
    public void ValidateWriteRequest_RejectsPostBeforeNowOrAfterEvent(int postDaysFromNow)
    {
        var request = ValidRequest() with { UtcPostTime = Now.AddDays(postDaysFromNow) };

        Assert.Contains("Post time", ScheduledEventRules.ValidateWriteRequest(request, Now));
    }

    private static ScheduledEventWriteRequest ValidRequest(
        short eventType = (short)ScheduledEventTypeEnum.RaidSignup,
        long channelId = 12345,
        DateTime? utcEventTime = null,
        IReadOnlyList<ScheduledEventResponseOption>? responseOptions = null) =>
        new(
            eventType,
            channelId,
            5,
            19,
            utcEventTime ?? Now.AddDays(1),
            7,
            "  Reset CM  ",
            responseOptions,
            30);

    [Fact]
    public void ValidateWriteRequest_HappyPath_ReturnsNull()
    {
        Assert.Null(ScheduledEventRules.ValidateWriteRequest(ValidRequest(), Now));
    }

    [Fact]
    public void ValidateWriteRequest_RejectsLegacyWvwSignup()
    {
        var error = ScheduledEventRules.ValidateWriteRequest(
            ValidRequest(eventType: (short)ScheduledEventTypeEnum.WvwRaidSignup),
            Now);

        Assert.Contains("consolidated", error);
    }

    [Fact]
    public void ValidateWriteRequest_RejectsPastEventTime()
    {
        var error = ScheduledEventRules.ValidateWriteRequest(
            ValidRequest(utcEventTime: Now.AddMinutes(-1)),
            Now);

        Assert.Contains("future", error);
    }

    [Fact]
    public void GetFormMetadata_ExposesSchedulingLimitsAndAllowedTypes()
    {
        var metadata = ScheduledEventRules.GetFormMetadata();

        Assert.Equal(256, metadata.MaxMessageLength);
        Assert.Equal(15, metadata.DefaultNotificationMinutesBeforeStart);
        Assert.Contains(metadata.EventTypes, e => e.EventType == (short)ScheduledEventTypeEnum.RaidSignup);
        Assert.DoesNotContain(metadata.EventTypes, e => e.EventType == (short)ScheduledEventTypeEnum.WvwRaidSignup);
        Assert.NotEmpty(metadata.DefaultSignupResponseOptions);
    }

    [Fact]
    public void BuildEvent_NormalizesValuesAndSerializesDefaultResponseOptions()
    {
        var entity = ScheduledEventPlanner.BuildEvent(999, ValidRequest(responseOptions: null));

        Assert.Equal(999, entity.GuildId);
        Assert.Equal(12345, entity.ChannelId);
        Assert.Equal("Reset CM", entity.Message);
        Assert.Equal(DateTimeKind.Utc, entity.UtcEventTime.Kind);
        Assert.Equal(["Join", "Can't Join", "Can Fill"],
            ScheduledEventResponseOptions.ForEvent(entity.EventType, entity.ResponseOptionsJson).Select(o => o.Label));
    }

    [Fact]
    public void ApplyForUpdate_PreservesExistingSignupOptionsWhenRequestOmitsOptions()
    {
        var existing = new ScheduledEvent
        {
            EventType = (short)ScheduledEventTypeEnum.RaidSignup,
            ResponseOptionsJson = ScheduledEventResponseOptions.Serialize([
                new ScheduledEventResponseOption("Scout", "👀", true)
            ])
        };

        ScheduledEventPlanner.ApplyForUpdate(existing, ValidRequest(responseOptions: null));

        var option = Assert.Single(ScheduledEventResponseOptions.ForEvent(existing.EventType, existing.ResponseOptionsJson));
        Assert.Equal("Scout", option.Label);
        Assert.True(option.Notify);
    }

    [Theory]
    [InlineData(14)]
    [InlineData(10)]
    public void ApplyForUpdate_ChangingIntervalMovesNextOccurrenceAfterLastPostedEvent(short intervalDays)
    {
        var request = ValidRequest(utcEventTime: Now.AddDays(7)) with { Hour = 9 };
        var existing = ScheduledEventPlanner.BuildEvent(999, request);
        existing.PostedEventTime = Now;

        ScheduledEventPlanner.ApplyForUpdate(existing, request with { RepeatIntervalDays = intervalDays });

        var expectedEventTime = Now.AddDays(intervalDays);
        var expectedPostTime = expectedEventTime.AddHours(-1);
        Assert.Equal(expectedEventTime, existing.UtcEventTime);
        Assert.Equal((short)expectedPostTime.DayOfWeek, existing.Day);
        Assert.Equal(Now, existing.PostedEventTime);
        Assert.Equal(expectedPostTime, ScheduledEventRecurrence.GetNextEventTime(existing, Now));
        Assert.False(ScheduledEventRecurrence.IsScheduledForFireTime(existing, Now.AddDays(7).AddHours(-1)));
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 2)]
    public void ApplyForUpdate_ChangingIntervalKeepsFirstOrExplicitlySelectedOccurrence(bool hasPosted, int dateChangeDays)
    {
        var request = ValidRequest(utcEventTime: Now.AddDays(7));
        var existing = ScheduledEventPlanner.BuildEvent(999, request);
        existing.PostedEventTime = hasPosted ? Now : null;
        var nextEventTime = request.UtcEventTime.AddDays(dateChangeDays);

        ScheduledEventPlanner.ApplyForUpdate(existing, request with
        {
            RepeatIntervalDays = 14,
            UtcEventTime = nextEventTime
        });

        Assert.Equal(nextEventTime, existing.UtcEventTime);
    }

    [Fact]
    public void ResponseOptions_SerializeAndNormalizeAllowedRoles()
    {
        var json = ScheduledEventResponseOptions.Serialize([
            new ScheduledEventResponseOption("Join", "✅", AllowedRoleIds: [" 100 ", "200", "100", ""])
        ]);

        var option = Assert.Single(ScheduledEventResponseOptions.ForEvent(
            (short)ScheduledEventTypeEnum.RaidSignup,
            json));

        Assert.Equal(["100", "200"], option.AllowedRoleIds);
    }

    [Fact]
    public void ResponseOptions_CanRespond_AllowsAnyoneWhenNoRolesConfigured()
    {
        var option = new ScheduledEventResponseOption("Join", "✅");

        Assert.True(ScheduledEventResponseOptions.CanRespond(option, []));
    }

    [Fact]
    public void ResponseOptions_CanRespond_RequiresAtLeastOneConfiguredRole()
    {
        var option = new ScheduledEventResponseOption("Join", "✅", AllowedRoleIds: ["100", "200"]);

        Assert.True(ScheduledEventResponseOptions.CanRespond(option, [50UL, 200UL]));
        Assert.False(ScheduledEventResponseOptions.CanRespond(option, [50UL, 60UL]));
    }

    [Fact]
    public void ValidateWriteRequest_RejectsInvalidAllowedRoleId()
    {
        var error = ScheduledEventRules.ValidateWriteRequest(
            ValidRequest(responseOptions:
            [
                new ScheduledEventResponseOption("Join", "✅", AllowedRoleIds: ["not-a-role"])
            ]),
            Now);

        Assert.Contains("role ids", error);
    }

    [Fact]
    public void Snapshot_CanDetectChangesAndRestoreMutableState()
    {
        var entity = ScheduledEventPlanner.BuildEvent(999, ValidRequest());
        entity.MessageId = 555;
        entity.PostedEventTime = Now.AddHours(1);
        var snapshot = ScheduledEventSnapshot.Capture(entity);

        entity.Message = "changed";
        Assert.False(snapshot.Matches(entity));

        snapshot.ApplyTo(entity);

        Assert.True(snapshot.Matches(entity));
        Assert.True(snapshot.IsPostedSignup);
    }

    [Fact]
    public void AdvanceAfterFire_UsesPersistedRepeatInterval()
    {
        var fired = new ScheduledEvent
        {
            Day = 5,
            UtcEventTime = Now
        };
        var persisted = new ScheduledEvent
        {
            Day = 5,
            RepeatIntervalDays = 4,
            UtcEventTime = Now
        };

        ScheduledEventRecurrence.AdvanceAfterFire(persisted, fired);

        Assert.Equal(Now.AddDays(4), persisted.UtcEventTime);
        Assert.Equal(2, persisted.Day);
    }
}
