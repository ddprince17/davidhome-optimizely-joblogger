using System.Runtime.CompilerServices;
using DavidHome.Optimizely.JobLogger.Contracts;
using DavidHome.Optimizely.JobLogger.Models;

// Let libraries built against the original Core assembly bind to the extracted types.
[assembly: TypeForwardedTo(typeof(IJobLogger))]
[assembly: TypeForwardedTo(typeof(IJobLogger<>))]
[assembly: TypeForwardedTo(typeof(IJobExecution))]
[assembly: TypeForwardedTo(typeof(IJobLogUrlProvider))]
[assembly: TypeForwardedTo(typeof(IJobLogStorage))]
[assembly: TypeForwardedTo(typeof(IJobLogWriter))]
[assembly: TypeForwardedTo(typeof(IJobOperationProvider))]
[assembly: TypeForwardedTo(typeof(IJobOperationScope))]
[assembly: TypeForwardedTo(typeof(JobRunOutcome))]
[assembly: TypeForwardedTo(typeof(JobStorageResult))]
[assembly: TypeForwardedTo(typeof(JobRun))]
[assembly: TypeForwardedTo(typeof(JobLogEntry))]
[assembly: TypeForwardedTo(typeof(JobLogStreamEvent))]
[assembly: TypeForwardedTo(typeof(JobRunPage))]
[assembly: TypeForwardedTo(typeof(JobLogJson))]
