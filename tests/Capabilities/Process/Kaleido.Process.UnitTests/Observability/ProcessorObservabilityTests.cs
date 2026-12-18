using System.Diagnostics;
using System.Diagnostics.Metrics;
using Kaleido.Exceptions;
using Kaleido.Observability;
using Kaleido.Storage;
using Kaleido.UnitTests;
using Microsoft.Extensions.Logging;

namespace Kaleido.Process.Observability.UnitTests;

public sealed class ProcessorObservabilityTests
    : SutFixture
{
    [Fact]
    public void BeginExecution_WhenDetailsIsNull_Throws()
    {
        var observability = CreateSut();

        var exception =
            Assert.Throws<ArgumentNullException>(() =>
                observability.BeginExecution(null!));

        Assert.Equal(
            "details",
            exception.ParamName);
    }

    [Fact]
    public void Observation_EmitsExpectedMetrics()
    {
        // MeterListener is process-global; isolate this test's measurements by
        // filtering on a unique processor.name tag so parallel tests don't leak in.
        var serviceName = $"test-processor-{Guid.NewGuid():N}";
        var observability = CreateSut(serviceName);

        using var listener = new MeterListener();
        var measurements = new List<(string InstrumentName, long Value)>();

        listener.InstrumentPublished = (instrument, meterListener) =>
        {
            if (instrument.Meter.Name == ProcessorTelemetry.MeterName)
            {
                meterListener.EnableMeasurementEvents(instrument);
            }
        };

        listener.SetMeasurementEventCallback<long>((instrument, measurement, tags, _) =>
        {
            foreach (var tag in tags)
            {
                if (tag.Key == KaleidoTelemetryTags.ProcessorName &&
                    tag.Value as string == serviceName)
                {
                    measurements.Add((instrument.Name, measurement));
                }
            }
        });

        listener.Start();

        using var executionObservation =
            observability.BeginExecution(
                new ProcessorExecutionObservationDetails(2));

        executionObservation.ContextInitialized(Guid.NewGuid());
        executionObservation.ContextLoaded(Guid.NewGuid());
        executionObservation.PlanBuilt(3, 2);
        executionObservation.ExecutionFailed(new InvalidOperationException("boom"));

        using var stepObservation =
            observability.BeginStep(
                new ProcessorStepObservationDetails(
                    "Step-A"));

        stepObservation.Canceled();
        stepObservation.StepFailed(new InvalidOperationException("boom"));

        using var handlerObservation =
            observability.BeginHandler(
                new ProcessorHandlerObservationDetails(
                    "Step-A"));

        handlerObservation.HandlerFailed(new InvalidOperationException("boom"));

        listener.RecordObservableInstruments();

        Assert.Contains(measurements, x => x == ("kaleido.processor.executions", 1));
        Assert.Contains(measurements, x => x == ("kaleido.processor.submitted_step_count", 2));
        Assert.Contains(measurements, x => x == ("kaleido.processor.contexts_initialized", 1));
        Assert.Contains(measurements, x => x == ("kaleido.processor.contexts_loaded", 1));
        Assert.Contains(measurements, x => x == ("kaleido.processor.plan_candidate_count", 3));
        Assert.Contains(measurements, x => x == ("kaleido.processor.plan_executable_count", 2));
        Assert.Contains(measurements, x => x == ("kaleido.processor.execution_failures", 1));
        Assert.Contains(measurements, x => x == ("kaleido.processor.step_executions", 1));
        Assert.Contains(measurements, x => x == ("kaleido.processor.step_cancellations", 1));
        Assert.Contains(measurements, x => x == ("kaleido.processor.step_failures", 1));
        Assert.Contains(measurements, x => x == ("kaleido.processor.handler_executions", 1));
        Assert.Contains(measurements, x => x == ("kaleido.processor.handler_failures", 1));
    }

    [Fact]
    public void ExecutionRejected_IsNotCountedAsAFailure_AndLogsAtDebug()
    {
        var serviceName = $"test-processor-{Guid.NewGuid():N}";
        var logger = new Mock<ILogger<ProcessorObservability>>();
        logger.Setup(x => x.IsEnabled(It.IsAny<LogLevel>())).Returns(true);
        var observability = CreateSut(serviceName, logger.Object);

        using var listener = new MeterListener();
        var failures = 0L;

        listener.InstrumentPublished = (instrument, meterListener) =>
        {
            if (instrument.Meter.Name == ProcessorTelemetry.MeterName && instrument.Name == "kaleido.processor.execution_failures")
            {
                meterListener.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>((_, measurement, tags, _) =>
        {
            foreach (var tag in tags)
            {
                if (tag.Key == KaleidoTelemetryTags.ProcessorName && tag.Value as string == serviceName)
                {
                    failures += measurement;
                }
            }
        });
        listener.Start();

        using (var observation = observability.BeginExecution(new ProcessorExecutionObservationDetails(1)))
        {
            observation.ExecutionRejected(new Kaleido.Exceptions.KaleidoValidationException(ProcessorErrorCodes.ProcessNotFound, "not found"), ProcessorErrorCodes.ProcessNotFound);
        }

        Assert.Equal(0, failures);
        logger.Verify(x => x.Log(LogLevel.Error, It.IsAny<EventId>(), It.IsAny<It.IsAnyType>(), It.IsAny<Exception?>(), It.IsAny<Func<It.IsAnyType, Exception?, string>>()), Times.Never);
        var rejected = Assert.Single(
            logger.Invocations,
            x => x.Method.Name == nameof(ILogger.Log) && x.Arguments[2].ToString()!.Contains(ProcessorErrorCodes.ProcessNotFound, StringComparison.Ordinal));
        Assert.Equal(LogLevel.Debug, rejected.Arguments[0]);
    }

    [Fact]
    public void BeginStep_WhenDetailsIsNull_Throws()
    {
        var observability = CreateSut();

        var exception =
            Assert.Throws<ArgumentNullException>(() =>
                observability.BeginStep(null!));

        Assert.Equal(
            "details",
            exception.ParamName);
    }

    [Fact]
    public void BeginHandler_WhenDetailsIsNull_Throws()
    {
        var observability = CreateSut();

        var exception =
            Assert.Throws<ArgumentNullException>(() =>
                observability.BeginHandler(null!));

        Assert.Equal(
            "details",
            exception.ParamName);
    }

    [Fact]
    public void ExecutionFailed_WhenExceptionIsNull_Throws()
    {
        var observability = CreateSut();

        using var observation =
            observability.BeginExecution(
                new ProcessorExecutionObservationDetails(1));

        var exception =
            Assert.Throws<ArgumentNullException>(() =>
                observation.ExecutionFailed(null!));

        Assert.Equal(
            "exception",
            exception.ParamName);
    }

    [Fact]
    public void StepFailed_WhenExceptionIsNull_Throws()
    {
        var observability = CreateSut();

        using var observation =
            observability.BeginStep(
                new ProcessorStepObservationDetails(
                    "Step-A"));

        var exception =
            Assert.Throws<ArgumentNullException>(() =>
                observation.StepFailed(null!));

        Assert.Equal(
            "exception",
            exception.ParamName);
    }

    [Fact]
    public void HandlerFailed_WhenExceptionIsNull_Throws()
    {
        var observability = CreateSut();

        using var observation =
            observability.BeginHandler(
                new ProcessorHandlerObservationDetails(
                    "Step-A"));

        var exception =
            Assert.Throws<ArgumentNullException>(() =>
                observation.HandlerFailed(null!));

        Assert.Equal(
            "exception",
            exception.ParamName);
    }

    [Fact]
    public void ExecutionObservation_ConcurrencyFailure_UsesProcessCode()
    {
        var serviceName = $"test-processor-{Guid.NewGuid():N}";
        var activities = new List<Activity>();
        using var listener = CreateActivityListener(activities);
        var observability = CreateSut(serviceName);

        using (var observation = observability.BeginExecution(new ProcessorExecutionObservationDetails(1)))
        {
            observation.ExecutionFailed(new ProcessConcurrencyException(Guid.NewGuid()));
        }

        var activity = Assert.Single(activities, x => x.GetTagItem(KaleidoTelemetryTags.ProcessorName) as string == serviceName);
        Assert.Equal(ActivityStatusCode.Error, activity.Status);
        Assert.Equal(ProcessorErrorCodes.ProcessConflict, activity.StatusDescription);
    }

    [Theory]
    [InlineData("configuration")]
    [InlineData("framework")]
    [InlineData("validation")]
    public void ExecutionObservation_KaleidoFailures_TagTheirCodes(string kind)
    {
        const string code = "pro_observability_probe";
        Exception failure = kind switch
        {
            "configuration" => new KaleidoConfigurationException(code, "Bad configuration."),
            "framework" => new KaleidoFrameworkException(code, "Bad operation."),
            _ => new KaleidoValidationException(code, "Bad input."),
        };
        var serviceName = $"test-processor-{Guid.NewGuid():N}";
        var activities = new List<Activity>();
        using var listener = CreateActivityListener(activities);
        var observability = CreateSut(serviceName);

        using (var observation = observability.BeginExecution(new ProcessorExecutionObservationDetails(1)))
        {
            observation.ExecutionFailed(failure);
        }

        var activity = Assert.Single(activities, x => x.GetTagItem(KaleidoTelemetryTags.ProcessorName) as string == serviceName);
        Assert.Equal(ActivityStatusCode.Error, activity.Status);
        Assert.Equal(code, activity.StatusDescription);
    }

    [Fact]
    public void ExecutionObservation_WithListener_TagsActivityAndLogsEachSignal()
    {
        var serviceName = $"test-processor-{Guid.NewGuid():N}";
        var processId = Guid.NewGuid();
        var logger = CreateEnabledLogger();
        var observability = CreateSut(serviceName, logger.Object);
        var activities = new List<Activity>();
        using var listener = CreateActivityListener(activities);

        using (var observation = observability.BeginExecution(new ProcessorExecutionObservationDetails(2)))
        {
            observation.ContextInitialized(processId);
            observation.ContextLoaded(processId);
            observation.PlanBuilt(3, 1);
            observation.ExecutionRejected(new InvalidOperationException("refused"), "rej_code");
            observation.InformationResponseRejected("Step-A", "info_code");
            observation.ExecutionCompleted(ProcessExecutionState.Complete);
            observation.ExecutionFailed(new InvalidOperationException("boom"));
        }

        var activity = Assert.Single(activities, x => x.GetTagItem(KaleidoTelemetryTags.ProcessorName) as string == serviceName);
        Assert.Equal(ProcessorTelemetry.ExecuteActivityName, activity.OperationName);
        Assert.Equal("REQ-001", activity.GetTagItem(KaleidoTelemetryTags.RequestId));
        Assert.Equal("calling-processor", activity.GetTagItem(KaleidoTelemetryTags.CallingProcessor));
        Assert.Equal("calling-step", activity.GetTagItem(KaleidoTelemetryTags.CallingStep));
        Assert.Equal(["pega", "mcp"], Assert.IsType<string[]>(activity.GetTagItem(KaleidoTelemetryTags.CallerChain)));
        Assert.Equal(processId.ToString(), activity.GetTagItem(KaleidoTelemetryTags.ProcessId));
        Assert.Equal(2, activity.GetTagItem(ProcessorTelemetry.TagSubmittedStepCount));
        Assert.Equal(3, activity.GetTagItem(ProcessorTelemetry.TagPlanCandidateCount));
        Assert.Equal(1, activity.GetTagItem(ProcessorTelemetry.TagPlanExecutableCount));
        Assert.Equal(nameof(ProcessExecutionState.Complete), activity.GetTagItem(ProcessorTelemetry.TagExecutionStatus));
        Assert.Equal(ActivityStatusCode.Error, activity.Status);
        Assert.Equal(nameof(InvalidOperationException), activity.StatusDescription);
        var events = activity.Events.Select(x => x.Name).ToList();
        Assert.Contains(ProcessorTelemetry.ContextInitializedEventName, events);
        Assert.Contains(ProcessorTelemetry.ContextLoadedEventName, events);
        Assert.Contains(ProcessorTelemetry.ExecutionCompletedEventName, events);
        var rejected = Assert.Single(activity.Events, x => x.Name == ProcessorTelemetry.ExecutionRejectedEventName);
        Assert.Equal("rej_code", rejected.Tags.Single(x => x.Key == ProcessorTelemetry.TagRejectionCode).Value);

        AssertLogged(logger, LogLevel.Debug, "Process execution started");
        AssertLogged(logger, LogLevel.Debug, "Process context initialized");
        AssertLogged(logger, LogLevel.Debug, "Process context loaded");
        AssertLogged(logger, LogLevel.Debug, "with 3 candidates and 1 executable steps");
        AssertLogged(logger, LogLevel.Debug, "was refused [rej_code]: refused");
        AssertLogged(logger, LogLevel.Debug, "Information response rejected");
        AssertLogged(logger, LogLevel.Information, "with state Complete");
        AssertLogged(logger, LogLevel.Error, "Process execution failed");
    }

    [Fact]
    public void BeginExecution_WithoutProcessIdOrCallingProcessor_OmitsThoseTags()
    {
        var serviceName = $"test-processor-{Guid.NewGuid():N}";
        var observability = CreateSut(serviceName, correlation: new KaleidoCorrelationContext { RequestId = "REQ-002" });
        var activities = new List<Activity>();
        using var listener = CreateActivityListener(activities);
        var measurements = new List<(string Name, KeyValuePair<string, object?>[] Tags)>();
        using var meterListener = CreateMeterListener(serviceName, measurements);

        observability.BeginExecution(new ProcessorExecutionObservationDetails(0)).Dispose();

        var activity = Assert.Single(activities, x => x.GetTagItem(KaleidoTelemetryTags.ProcessorName) as string == serviceName);
        Assert.Null(activity.GetTagItem(KaleidoTelemetryTags.ProcessId));
        Assert.Null(activity.GetTagItem(KaleidoTelemetryTags.CallingProcessor));
        var executions = Assert.Single(measurements, x => x.Name == ProcessorTelemetry.ExecutionsCounterName);
        Assert.DoesNotContain(executions.Tags, x => x.Key == KaleidoTelemetryTags.CallingProcessor);
    }

    // #453: the calling processor is a caller-supplied header, so many distinct values must not create
    // many metric series; the span keeps the per-hop detail.
    [Fact]
    public void BeginExecution_ManyCallingProcessors_KeepTheMetricDimensionsBounded_AndTagTheSpan()
    {
        var serviceName = $"test-processor-{Guid.NewGuid():N}";
        var activities = new List<Activity>();
        using var listener = CreateActivityListener(activities);
        var measurements = new List<(string Name, KeyValuePair<string, object?>[] Tags)>();
        using var meterListener = CreateMeterListener(serviceName, measurements);

        for (var i = 0; i < 50; i++)
        {
            CreateSut(serviceName, correlation: new KaleidoCorrelationContext { RequestId = $"REQ-{i}", CallingProcessorName = $"caller-{i}" })
                .BeginExecution(new ProcessorExecutionObservationDetails(1))
                .Dispose();
        }

        var executions = measurements.Where(x => x.Name is ProcessorTelemetry.ExecutionsCounterName or ProcessorTelemetry.SubmittedStepCountHistogramName).ToArray();
        Assert.Equal(100, executions.Length);
        Assert.All(executions, x => Assert.Equal([KaleidoTelemetryTags.ProcessorName], x.Tags.Select(t => t.Key)));
        Assert.Equal(
            Enumerable.Range(0, 50).Select(i => $"caller-{i}"),
            activities.Where(x => x.GetTagItem(KaleidoTelemetryTags.ProcessorName) as string == serviceName)
                .Select(x => x.GetTagItem(KaleidoTelemetryTags.CallingProcessor) as string));
    }

    [Fact]
    public void InformationResponseRejected_CountsWithStepAndCodeTags()
    {
        var serviceName = $"test-processor-{Guid.NewGuid():N}";
        var observability = CreateSut(serviceName);
        var measurements = new List<(string Name, KeyValuePair<string, object?>[] Tags)>();
        using var meterListener = CreateMeterListener(serviceName, measurements);

        using (var observation = observability.BeginExecution(new ProcessorExecutionObservationDetails(1)))
        {
            observation.InformationResponseRejected("Step-A", "info_code");
            observation.ExecutionCompleted(ProcessExecutionState.AwaitingInformation);
        }

        var rejected = Assert.Single(measurements, x => x.Name == ProcessorTelemetry.InformationResponsesRejectedCounterName);
        Assert.Contains(rejected.Tags, x => x.Key == ProcessorTelemetry.TagStepName && (string?)x.Value == "Step-A");
        Assert.Contains(rejected.Tags, x => x.Key == ProcessorTelemetry.TagRejectionCode && (string?)x.Value == "info_code");
        Assert.Contains(measurements, x => x.Name == ProcessorTelemetry.ExecutionDurationHistogramName);
    }

    [Fact]
    public void StepObservation_WithListener_TagsActivityAndLogsEachSignal()
    {
        var serviceName = $"test-processor-{Guid.NewGuid():N}";
        var stepName = $"Step-{Guid.NewGuid():N}";
        var logger = CreateEnabledLogger();
        var observability = CreateSut(serviceName, logger.Object);
        var activities = new List<Activity>();
        using var listener = CreateActivityListener(activities);
        var measurements = new List<(string Name, KeyValuePair<string, object?>[] Tags)>();
        using var meterListener = CreateMeterListener(serviceName, measurements);

        using (var observation = observability.BeginStep(new ProcessorStepObservationDetails(stepName, IsInformationStep: true)))
        {
            observation.DecisionRecorded("Success", "Completed");
            observation.InformationRequested("REQ-INFO");
            observation.Canceled();
            observation.StepFailed(new InvalidOperationException("step boom"));
        }

        var activity = Assert.Single(activities, x => x.GetTagItem(ProcessorTelemetry.TagStepName) as string == stepName);
        Assert.Equal(ProcessorTelemetry.StepActivityName, activity.OperationName);
        Assert.Equal("information", activity.GetTagItem(ProcessorTelemetry.TagStepKind));
        Assert.Equal("Success", activity.GetTagItem(ProcessorTelemetry.TagDecisionType));
        Assert.Equal("Completed", activity.GetTagItem(ProcessorTelemetry.TagExecutionStatus));
        Assert.Equal("REQ-INFO", activity.GetTagItem(ProcessorTelemetry.TagInformationRequestId));
        Assert.Equal(ActivityStatusCode.Error, activity.Status);
        var events = activity.Events.Select(x => x.Name).ToList();
        Assert.Contains(ProcessorTelemetry.InformationRequestedEventName, events);
        Assert.Contains(ProcessorTelemetry.StepCanceledEventName, events);

        var requested = Assert.Single(measurements, x => x.Name == ProcessorTelemetry.InformationRequestsCounterName);
        Assert.Contains(requested.Tags, x => x.Key == ProcessorTelemetry.TagStepName && (string?)x.Value == stepName);
        Assert.Contains(measurements, x => x.Name == ProcessorTelemetry.StepDurationHistogramName);

        AssertLogged(logger, LogLevel.Debug, "Process step execution started");
        AssertLogged(logger, LogLevel.Debug, "decision Success status Completed");
        AssertLogged(logger, LogLevel.Debug, "Information request REQ-INFO presented");
        AssertLogged(logger, LogLevel.Warning, "Process step execution was canceled");
        AssertLogged(logger, LogLevel.Error, "Process step execution failed");
    }

    // #537: the handler ran, but its outcome was not saved. Kept for recovery, it is a Warning; lost
    // (not kept, or a conflict), it is Critical with what an operator reconciles from.
    [Theory]
    [InlineData(nameof(Recovery.UnsavedOutcome.PendingRecovery), "pending_recovery", LogLevel.Warning)]
    [InlineData(nameof(Recovery.UnsavedOutcome.NotSaved), "not_saved", LogLevel.Critical)]
    [InlineData(nameof(Recovery.UnsavedOutcome.Conflict), "conflict", LogLevel.Critical)]
    public void StepObservation_OutcomeUnsaved_MarksTheStep_CountsIt_AndLogsByWhatBecameOfIt(string outcomeName, string tag, LogLevel level)
    {
        var serviceName = $"test-processor-{Guid.NewGuid():N}";
        var stepName = $"Step-{Guid.NewGuid():N}";
        var logger = CreateEnabledLogger();
        var observability = CreateSut(serviceName, logger.Object);
        var activities = new List<Activity>();
        using var listener = CreateActivityListener(activities);
        var measurements = new List<(string Name, KeyValuePair<string, object?>[] Tags)>();
        using var meterListener = CreateMeterListener(serviceName, measurements);
        var outcome = Enum.Parse<Recovery.UnsavedOutcome>(outcomeName);
        var attempted = new Context.ProcessContext { ProcessId = Guid.NewGuid(), ProcessorName = serviceName, Version = 3, State = ProcessExecutionState.Complete };

        using (var observation = observability.BeginStep(new ProcessorStepObservationDetails(stepName)))
        {
            observation.OutcomeUnsaved(outcome, attempted, new KaleidoOutboxEvent { EventId = Guid.NewGuid(), EventType = "e", Payload = "{\"redacted\":true}", OccurredUtc = DateTimeOffset.UnixEpoch }, new InvalidOperationException("store down"));
        }

        var activity = Assert.Single(activities, x => x.GetTagItem(ProcessorTelemetry.TagStepName) as string == stepName);
        Assert.Equal(ActivityStatusCode.Error, activity.Status);
        var unsavedEvent = Assert.Single(activity.Events, x => x.Name == ProcessorTelemetry.StepOutcomeUnsavedEventName);
        Assert.Equal(tag, unsavedEvent.Tags.Single(x => x.Key == ProcessorTelemetry.TagUnsavedOutcome).Value);

        var counted = Assert.Single(measurements, x => x.Name == ProcessorTelemetry.OutcomesUnsavedCounterName);
        Assert.Contains(counted.Tags, x => x.Key == ProcessorTelemetry.TagUnsavedOutcome && (string?)x.Value == tag);
        Assert.Contains(counted.Tags, x => x.Key == ProcessorTelemetry.TagStepName && (string?)x.Value == stepName);

        AssertLogged(logger, level, attempted.ProcessId.ToString());

        if (level == LogLevel.Critical)
        {
            AssertLogged(logger, LogLevel.Critical, "{\"redacted\":true}");
        }
    }

    [Fact]
    public void RecoveryObservation_TagsItsActivity_CountsRecoveredAndParked_AndLogsEachSignal()
    {
        var serviceName = $"test-processor-{Guid.NewGuid():N}";
        var stepName = $"Step-{Guid.NewGuid():N}";
        var processId = Guid.NewGuid();
        var logger = CreateEnabledLogger();
        var observability = CreateSut(serviceName, logger.Object);
        var activities = new List<Activity>();
        using var listener = CreateActivityListener(activities);
        var measurements = new List<(string Name, KeyValuePair<string, object?>[] Tags)>();
        using var meterListener = CreateMeterListener(serviceName, measurements);
        var outcome = new Recovery.PendingOutcome { Context = new Context.ProcessContext { ProcessId = processId, ProcessorName = serviceName }, StepName = stepName };

        using (var observation = observability.BeginRecovery(new ProcessorRecoveryObservationDetails(processId, stepName, 2)))
        {
            observation.Retrying(new TimeoutException("still down"));
            observation.Recovered();
            observation.Parked("expired", new TimeoutException("gave up"), outcome);
        }

        var activity = Assert.Single(activities, x => x.GetTagItem(ProcessorTelemetry.TagStepName) as string == stepName);
        Assert.Equal(ProcessorTelemetry.RecoverActivityName, activity.OperationName);
        Assert.Equal(processId.ToString(), activity.GetTagItem(KaleidoTelemetryTags.ProcessId));
        Assert.Equal(2, activity.GetTagItem(ProcessorTelemetry.TagRecoveryAttempt));
        Assert.Equal(ActivityStatusCode.Error, activity.Status);

        Assert.Single(measurements, x => x.Name == ProcessorTelemetry.OutcomesRecoveredCounterName);
        var parked = Assert.Single(measurements, x => x.Name == ProcessorTelemetry.OutcomesParkedCounterName);
        Assert.Contains(parked.Tags, x => x.Key == ProcessorTelemetry.TagParkReason && (string?)x.Value == "expired");

        AssertLogged(logger, LogLevel.Warning, "could not be saved");
        AssertLogged(logger, LogLevel.Information, "was saved");
        AssertLogged(logger, LogLevel.Critical, "was given up");
    }

    [Fact]
    public void BeginRecovery_AndTheUnsavedAndParkedSignals_RejectMissingArguments()
    {
        var observability = CreateSut();
        using var step = observability.BeginStep(new ProcessorStepObservationDetails("Step-A"));
        using var recovery = observability.BeginRecovery(new ProcessorRecoveryObservationDetails(Guid.NewGuid(), "Step-A", 1));
        var context = new Context.ProcessContext { ProcessId = Guid.NewGuid(), ProcessorName = "test-processor" };

        Assert.Throws<ArgumentNullException>(() => observability.BeginRecovery(null!));
        Assert.Throws<ArgumentNullException>(() => step.OutcomeUnsaved(Recovery.UnsavedOutcome.NotSaved, null!, null, new InvalidOperationException()));
        Assert.Throws<ArgumentNullException>(() => step.OutcomeUnsaved(Recovery.UnsavedOutcome.NotSaved, context, null, null!));
        Assert.Throws<ArgumentNullException>(() => recovery.Retrying(null!));
        Assert.Throws<ArgumentNullException>(() => recovery.Parked("conflict", null!, new Recovery.PendingOutcome { Context = context, StepName = "Step-A" }));
        Assert.Throws<ArgumentNullException>(() => recovery.Parked("conflict", new InvalidOperationException(), null!));
    }

    [Fact]
    public void StepObservation_StepValidationFailed_IsRecordedAsACallerErrorNotAFailure()
    {
        var serviceName = $"test-processor-{Guid.NewGuid():N}";
        var stepName = $"Step-{Guid.NewGuid():N}";
        var logger = CreateEnabledLogger();
        var observability = CreateSut(serviceName, logger.Object);
        var activities = new List<Activity>();
        using var listener = CreateActivityListener(activities);
        var measurements = new List<(string Name, KeyValuePair<string, object?>[] Tags)>();
        using var meterListener = CreateMeterListener(serviceName, measurements);

        using (var observation = observability.BeginStep(new ProcessorStepObservationDetails(stepName)))
        {
            observation.StepValidationFailed("pro_custom_validation");
        }

        var activity = Assert.Single(activities, x => x.GetTagItem(ProcessorTelemetry.TagStepName) as string == stepName);
        Assert.NotEqual(ActivityStatusCode.Error, activity.Status);
        var refused = Assert.Single(activity.Events, x => x.Name == ProcessorTelemetry.StepValidationFailedEventName);
        Assert.Contains(refused.Tags, x => x.Key == ProcessorTelemetry.TagRejectionCode && (string?)x.Value == "pro_custom_validation");
        Assert.DoesNotContain(measurements, x => x.Name == ProcessorTelemetry.StepFailuresCounterName);
        AssertLogged(logger, LogLevel.Debug, "pro_custom_validation");
        logger.Verify(x => x.Log(LogLevel.Error, It.IsAny<EventId>(), It.IsAny<It.IsAnyType>(), It.IsAny<Exception?>(), It.IsAny<Func<It.IsAnyType, Exception?, string>>()), Times.Never);
    }

    [Fact]
    public void StepObservation_OfAPropertiesStep_IsTaggedAsSuch_AndCountsTheCancellation()
    {
        var serviceName = $"test-processor-{Guid.NewGuid():N}";
        var stepName = $"Step-{Guid.NewGuid():N}";
        var observability = CreateSut(serviceName);
        var activities = new List<Activity>();
        using var listener = CreateActivityListener(activities);
        var measurements = new List<(string Name, KeyValuePair<string, object?>[] Tags)>();
        using var meterListener = CreateMeterListener(serviceName, measurements);

        using (var observation = observability.BeginStep(new ProcessorStepObservationDetails(stepName)))
        {
            observation.Canceled();
        }

        var activity = Assert.Single(activities, x => x.GetTagItem(ProcessorTelemetry.TagStepName) as string == stepName);
        Assert.Equal("properties", activity.GetTagItem(ProcessorTelemetry.TagStepKind));
        var canceled = Assert.Single(measurements, x => x.Name == ProcessorTelemetry.StepCancellationsCounterName);
        Assert.Contains(canceled.Tags, x => x.Key == ProcessorTelemetry.TagStepName && (string?)x.Value == stepName);
        Assert.DoesNotContain(measurements, x => x.Name == ProcessorTelemetry.StepFailuresCounterName);
    }

    [Fact]
    public void StepObservation_WithoutListener_StillRecordsMetrics()
    {
        var serviceName = $"test-processor-{Guid.NewGuid():N}";
        var observability = CreateSut(serviceName);
        var measurements = new List<(string Name, KeyValuePair<string, object?>[] Tags)>();
        using var meterListener = CreateMeterListener(serviceName, measurements);

        using (var observation = observability.BeginStep(new ProcessorStepObservationDetails("Step-B")))
        {
            observation.DecisionRecorded("Failure", "Failed");
            observation.InformationRequested("REQ-B");
            observation.StepFailed(new InvalidOperationException("boom"));
        }

        Assert.Contains(measurements, x => x.Name == ProcessorTelemetry.InformationRequestsCounterName);
        Assert.Contains(measurements, x => x.Name == ProcessorTelemetry.StepFailuresCounterName);
    }

    [Fact]
    public void HandlerObservation_WithListener_TagsActivityAndLogs()
    {
        var serviceName = $"test-processor-{Guid.NewGuid():N}";
        var stepName = $"Step-{Guid.NewGuid():N}";
        var logger = CreateEnabledLogger();
        var observability = CreateSut(serviceName, logger.Object);
        var activities = new List<Activity>();
        using var listener = CreateActivityListener(activities);

        using (var observation = observability.BeginHandler(new ProcessorHandlerObservationDetails(stepName)))
        {
            observation.HandlerFailed(new InvalidOperationException("handler boom"));
        }

        var activity = Assert.Single(activities, x => x.GetTagItem(ProcessorTelemetry.TagStepName) as string == stepName);
        Assert.Equal(ProcessorTelemetry.StepHandlerActivityName, activity.OperationName);
        Assert.Equal(ActivityStatusCode.Error, activity.Status);
        Assert.Equal(nameof(InvalidOperationException), activity.StatusDescription);
        AssertLogged(logger, LogLevel.Trace, "Process handler execution started");
        AssertLogged(logger, LogLevel.Error, "Process handler execution failed");
    }

    private static Mock<ILogger<ProcessorObservability>> CreateEnabledLogger()
    {
        var logger = new Mock<ILogger<ProcessorObservability>>();
        logger.Setup(x => x.IsEnabled(It.IsAny<LogLevel>())).Returns(true);
        return logger;
    }

    private static void AssertLogged(Mock<ILogger<ProcessorObservability>> logger, LogLevel level, string fragment)
    {
        var log = logger.Invocations.First(x => x.Method.Name == nameof(ILogger.Log) &&
            (LogLevel)x.Arguments[0] == level &&
            x.Arguments[2].ToString()!.Contains(fragment, StringComparison.Ordinal));
        var state = Assert.IsAssignableFrom<IEnumerable<KeyValuePair<string, object?>>>(log.Arguments[2]);
        Assert.Contains(state, field => field.Key == "{OriginalFormat}");
    }

    private static ActivityListener CreateActivityListener(List<Activity> activities)
    {
        var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == ProcessorTelemetry.ActivitySourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity =>
            {
                lock (activities)
                {
                    activities.Add(activity);
                }
            },
        };
        ActivitySource.AddActivityListener(listener);
        return listener;
    }

    private static MeterListener CreateMeterListener(
        string serviceName,
        List<(string Name, KeyValuePair<string, object?>[] Tags)> measurements)
    {
        var listener = new MeterListener
        {
            InstrumentPublished = (instrument, meterListener) =>
            {
                if (instrument.Meter.Name == ProcessorTelemetry.MeterName)
                {
                    meterListener.EnableMeasurementEvents(instrument);
                }
            },
        };

        void Record(Instrument instrument, ReadOnlySpan<KeyValuePair<string, object?>> tags)
        {
            var copy = tags.ToArray();
            if (copy.Any(x => x.Key == KaleidoTelemetryTags.ProcessorName && x.Value as string == serviceName))
            {
                lock (measurements)
                {
                    measurements.Add((instrument.Name, copy));
                }
            }
        }

        listener.SetMeasurementEventCallback<long>((instrument, _, tags, _) => Record(instrument, tags));
        listener.SetMeasurementEventCallback<double>((instrument, _, tags, _) => Record(instrument, tags));
        listener.Start();
        return listener;
    }

    private static ProcessorObservability CreateSut(
        string serviceName = "test-processor",
        ILogger<ProcessorObservability>? logger = null,
        KaleidoCorrelationContext? correlation = null)
    {
        var correlationAccessor =
            new Mock<IKaleidoCorrelationContextAccessor>();

        correlationAccessor
            .SetupGet(x => x.Current)
            .Returns(
                correlation ?? new KaleidoCorrelationContext
                {
                    RequestId = "REQ-001",
                    ProcessId = Guid.NewGuid(),
                    CallingProcessorName = "calling-processor",
                    CallingStepName = "calling-step",
                    CallerChain = ["pega", "mcp"],
                });

        return new ProcessorObservability(
            correlationAccessor.Object,
            new KaleidoServiceOptions { ServiceName = serviceName, ServiceVersion = "1", DisplayName = "Test Processor" },
            logger ?? Mock.Of<ILogger<ProcessorObservability>>());
    }
}
