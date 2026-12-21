using System;
using System.Collections.Generic;
using FtpSysPro.Core.Models;
using Newtonsoft.Json;

namespace FtpSysPro.Core.Ipc
{
    public static class IpcConstants
    {
        public const string PipeName = "FtpSysPro.Service.Pipe";
        public const int DefaultTimeoutMs = 15000;
        public const int MaxMessageChars = 8 * 1024 * 1024; // 8M chars (~8-16 MB) hard cap against DoS
    }

    public class IpcMessage
    {
        public string MessageId { get; set; } = Guid.NewGuid().ToString("N");
        public string Action { get; set; } = string.Empty;
        public string PayloadJson { get; set; } = string.Empty;
    }

    public class BackupCompletion
    {
        public string RunId { get; set; }
        public string JobName { get; set; }
        public JobExecutionStatus Status { get; set; }
        public DateTime CompletedUtc { get; set; }
        public int BackedUpFiles { get; set; }
        public long BackedUpBytes { get; set; }
    }

    public class IpcResponse
    {
        public string MessageId { get; set; } = string.Empty;
        public bool Success { get; set; }
        public string ErrorMessage { get; set; } = string.Empty;
        public string PayloadJson { get; set; } = string.Empty;
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public List<BackupCompletion> BackupCompletions { get; set; }

        public static IpcResponse Ok(string messageId, object payload = null)
        {
            return new IpcResponse
            {
                MessageId = messageId,
                Success = true,
                PayloadJson = payload != null ? Newtonsoft.Json.JsonConvert.SerializeObject(payload) : null
            };
        }

        public static IpcResponse Fail(string messageId, string error)
        {
            return new IpcResponse
            {
                MessageId = messageId,
                Success = false,
                ErrorMessage = error
            };
        }
    }

    public static class IpcActions
    {
        public const string Ping = "Ping";
        public const string GetConfig = "GetConfig";
        public const string SaveConfig = "SaveConfig";
        public const string RunJob = "RunJob"; // Payload: RunJobRequest
        public const string StopJob = "StopJob"; // Payload: JobId
        public const string TestConnection = "TestConnection"; // Payload: DestinationConfig
        public const string SendTestEmail = "SendTestEmail"; // Payload: TestEmailRequest
        public const string GetHistory = "GetHistory"; // Payload: JobId
        public const string ListBackupSets = "ListBackupSets"; // Payload: JobId
        public const string Restore = "Restore"; // Payload: RestoreRequest
        public const string GetRunningJobs = "GetRunningJobs";
    }

    public class RunJobRequest
    {
        public string JobId { get; set; } = string.Empty;
        public BackupType BackupType { get; set; } = BackupType.Incremental;
    }

    public class TestEmailRequest
    {
        public SmtpSettings Settings { get; set; }
        public string Recipient { get; set; }
    }

    public class ListBackupSetsRequest
    {
        public string JobId { get; set; } = string.Empty;
        public DestinationConfig CustomDestination { get; set; }
        public string RemoteRoot { get; set; } = string.Empty;
    }

    public class RestoreRequest
    {
        public string JobId { get; set; } = string.Empty;
        public DestinationConfig CustomDestination { get; set; }
        public string RemoteRoot { get; set; } = string.Empty;
        public string BackupSetId { get; set; } = string.Empty;
        public string TargetDirectory { get; set; } = string.Empty;
        public bool OverwriteExisting { get; set; } = true;
        public string ZipPassword { get; set; } = string.Empty;
        public string ZipPasswordProtected { get; set; } = string.Empty;
        public string SelectedSubFolder { get; set; } = string.Empty;

        [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
        public List<string> SelectedSubFolders { get; set; } = new List<string>();
    }
}
