using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using FtpSysPro.Core.Config;
using FtpSysPro.Core.Destinations;
using FtpSysPro.Core.Models;
using Newtonsoft.Json;
using Serilog;

namespace FtpSysPro.Core.Engine
{
    public class RetentionManager
    {
        private static readonly Regex DirSetPattern = new Regex(
            @"^(.*?)(?:_|^)(\d{8}_\d{6})(?:_\d+)?_(FULL|INCR)$",
            RegexOptions.IgnoreCase);

        private static readonly Regex ZipSetPattern = new Regex(
            @"^(.*?)(?:_|^)(\d{8}_\d{6})(?:_\d+)?_(FULL|INCR)\.zip$",
            RegexOptions.IgnoreCase);

        private readonly IDestination _destination;
        private readonly ConfigStore _configStore;
        private readonly string _jobId;

        public RetentionManager(IDestination destination, ConfigStore configStore = null, string jobId = null)
        {
            _destination = destination ?? throw new ArgumentNullException(nameof(destination));
            _configStore = configStore;
            _jobId = jobId;
        }

        public async Task<int> ApplyRetentionAsync(
            string jobRemoteRoot,
            RetentionPolicy policy,
            CancellationToken cancellationToken = default)
        {
            if (policy == null || policy.Type == RetentionType.KeepAll)
                return 0;

            var items = await _destination.ListAsync(jobRemoteRoot, cancellationToken);
            var manifests = new List<BackupSetManifest>();

            // Build lookup of local manifests if available so chain links are known even with zero-pollute destination
            var localLookup = new Dictionary<string, BackupSetManifest>(StringComparer.OrdinalIgnoreCase);
            if (_configStore != null && !string.IsNullOrEmpty(_jobId))
            {
                foreach (var lm in _configStore.LoadLocalManifestSummaries(_jobId))
                {
                    if (!string.IsNullOrEmpty(lm.BackupSetId))
                        localLookup[lm.BackupSetId] = lm;
                }
            }

            foreach (var item in items)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (item.IsDirectory && item.Name.StartsWith(BackupEngine.StagingDirectoryPrefix, StringComparison.Ordinal))
                    continue;

                if (item.Name.EndsWith(".manifest.json", StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        var expectedSetId = item.Name.Substring(0, item.Name.Length - ".manifest.json".Length);
                        using (var stream = await _destination.OpenReadStreamAsync(item.FullPath, cancellationToken))
                        using (var reader = new StreamReader(stream))
                        {
                            var json = await reader.ReadToEndAsync();
                            var m = JsonConvert.DeserializeObject<BackupSetManifest>(json);
                            if (m != null &&
                                IsSafeSingleSegmentName(m.BackupSetId) &&
                                string.Equals(m.BackupSetId, expectedSetId, StringComparison.OrdinalIgnoreCase) &&
                                (string.IsNullOrEmpty(m.ArchiveFileName) || IsSafeSingleSegmentName(m.ArchiveFileName)) &&
                                !manifests.Any(x => x.BackupSetId.Equals(m.BackupSetId, StringComparison.OrdinalIgnoreCase)))
                            {
                                manifests.Add(m);
                            }
                        }
                    }
                    catch { }
                }
                else if (item.IsDirectory)
                {
                    bool loaded = false;
                    var subManifestPath = $"{item.FullPath}/manifest.json";
                    if (await _destination.FileExistsAsync(subManifestPath, cancellationToken))
                    {
                        try
                        {
                            using (var stream = await _destination.OpenReadStreamAsync(subManifestPath, cancellationToken))
                            using (var reader = new StreamReader(stream))
                            {
                                var json = await reader.ReadToEndAsync();
                                var m = JsonConvert.DeserializeObject<BackupSetManifest>(json);
                                if (m != null && string.Equals(m.BackupSetId, item.Name, StringComparison.OrdinalIgnoreCase)
                                    && !manifests.Any(x => x.BackupSetId.Equals(m.BackupSetId, StringComparison.OrdinalIgnoreCase)))
                                {
                                    manifests.Add(m);
                                    loaded = true;
                                }
                            }
                        }
                        catch { }
                    }

                    if (!loaded && !manifests.Any(x => x.BackupSetId.Equals(item.Name, StringComparison.OrdinalIgnoreCase)))
                    {
                        var match = DirSetPattern.Match(item.Name);
                        if (match.Success)
                        {
                            string prefix = match.Groups[1].Value;
                            string dateStr = match.Groups[2].Value;
                            string typeStr = match.Groups[3].Value.ToUpperInvariant();
                            var dateStyle = string.IsNullOrEmpty(prefix)
                                ? (DateTimeStyles.AssumeLocal | DateTimeStyles.AdjustToUniversal)
                                : (DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
                            if (DateTime.TryParseExact(dateStr, "yyyyMMdd_HHmmss", CultureInfo.InvariantCulture,
                                    dateStyle, out var dt))
                            {
                                localLookup.TryGetValue(item.Name, out var local);
                                manifests.Add(new BackupSetManifest
                                {
                                    BackupSetId = item.Name,
                                    CreatedUtc = local?.CreatedUtc ?? dt,
                                    BackupType = typeStr == "FULL" ? BackupType.Full : BackupType.Incremental,
                                    BaseFullBackupSetId = typeStr == "FULL"
                                        ? item.Name
                                        : (local?.BaseFullBackupSetId ?? string.Empty),
                                    IsCompressed = false
                                });
                            }
                        }
                    }
                }
                else if (item.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                {
                    var match = ZipSetPattern.Match(item.Name);
                    if (match.Success)
                    {
                        string prefix = match.Groups[1].Value;
                        string dateStr = match.Groups[2].Value;
                        string typeStr = match.Groups[3].Value.ToUpperInvariant();
                        var dateStyle = string.IsNullOrEmpty(prefix)
                            ? (DateTimeStyles.AssumeLocal | DateTimeStyles.AdjustToUniversal)
                            : (DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
                        if (DateTime.TryParseExact(dateStr, "yyyyMMdd_HHmmss", CultureInfo.InvariantCulture,
                                dateStyle, out var dt))
                        {
                            var setId = Path.GetFileNameWithoutExtension(item.Name);
                            if (!manifests.Any(m => m.BackupSetId.Equals(setId, StringComparison.OrdinalIgnoreCase)))
                            {
                                localLookup.TryGetValue(setId, out var local);
                                manifests.Add(new BackupSetManifest
                                {
                                    BackupSetId = setId,
                                    CreatedUtc = local?.CreatedUtc ?? dt,
                                    BackupType = typeStr == "FULL" ? BackupType.Full : BackupType.Incremental,
                                    BaseFullBackupSetId = typeStr == "FULL"
                                        ? setId
                                        : (local?.BaseFullBackupSetId ?? string.Empty),
                                    IsCompressed = true,
                                    ArchiveFileName = item.Name
                                });
                            }
                        }
                    }
                }
            }

            if (manifests.Count == 0)
                return 0;

            // Deterministically reconstruct missing BaseFullBackupSetId links by chronological order
            // so zero-pollute destinations ALWAYS bind incrementals to their preceding Full backup
            // and NEVER treat each incremental as an independent chain.
            var chronological = manifests
                .OrderBy(m => m.CreatedUtc)
                .ThenBy(m => m.BackupType == BackupType.Full ? 0 : 1)
                .ThenBy(m => ParseSetSequenceNumber(m.BackupSetId))
                .ThenBy(m => m.BackupSetId, StringComparer.OrdinalIgnoreCase)
                .ToList();

            var knownFullIds = new HashSet<string>(
                chronological.Where(m => m.BackupType == BackupType.Full).Select(m => m.BackupSetId),
                StringComparer.OrdinalIgnoreCase);

            string currentFullId = null;
            foreach (var m in chronological)
            {
                if (m.BackupType == BackupType.Full)
                {
                    m.BaseFullBackupSetId = m.BackupSetId;
                    currentFullId = m.BackupSetId;
                }
                else
                {
                    // Only infer BaseFullBackupSetId when missing (zero-pollute discovery).
                    // Never re-parent an orphaned incremental whose known BaseFull was already deleted onto an older unrelated Full!
                    if (string.IsNullOrEmpty(m.BaseFullBackupSetId) && !string.IsNullOrEmpty(currentFullId))
                    {
                        m.BaseFullBackupSetId = currentFullId;
                    }
                }
            }

            // Separate valid Full-anchored chains from any pre-existing orphaned incrementals (no base Full exists)
            var fullChains = chronological
                .Where(m => !string.IsNullOrEmpty(m.BaseFullBackupSetId) && knownFullIds.Contains(m.BaseFullBackupSetId))
                .GroupBy(m => m.BaseFullBackupSetId, StringComparer.OrdinalIgnoreCase)
                .OrderBy(g => g.Min(m => m.CreatedUtc))
                .ToList();

            var orphanIncrementals = chronological
                .Where(m => string.IsNullOrEmpty(m.BaseFullBackupSetId) || !knownFullIds.Contains(m.BaseFullBackupSetId))
                .ToList();

            var setsToDelete = new List<BackupSetManifest>();

            if (policy.Type == RetentionType.KeepFullCount && policy.KeepFullCount > 0)
            {
                // Prune any orphaned incrementals that precede the oldest retained Full chain
                if (fullChains.Count >= policy.KeepFullCount)
                {
                    var oldestRetainedFullStart = fullChains
                        .Skip(fullChains.Count - policy.KeepFullCount)
                        .First()
                        .Min(m => m.CreatedUtc);

                    setsToDelete.AddRange(orphanIncrementals.Where(o => o.CreatedUtc < oldestRetainedFullStart));
                }

                if (fullChains.Count > policy.KeepFullCount)
                {
                    var chainsToRemove = fullChains.Take(fullChains.Count - policy.KeepFullCount);
                    foreach (var chain in chainsToRemove)
                    {
                        setsToDelete.AddRange(chain);
                    }
                }
            }
            else if (policy.Type == RetentionType.KeepDays && policy.KeepDays > 0)
            {
                var cutoff = DateTime.UtcNow.AddDays(-policy.KeepDays);

                foreach (var chain in fullChains)
                {
                    // Only prune chain if the ENTIRE chain (including its latest incremental) is older than cutoff
                    var latestInChain = chain.Max(m => m.CreatedUtc);
                    if (latestInChain < cutoff)
                    {
                        setsToDelete.AddRange(chain);
                    }
                }

                foreach (var orphan in orphanIncrementals)
                {
                    if (orphan.CreatedUtc < cutoff)
                    {
                        setsToDelete.Add(orphan);
                    }
                }
            }

            // Delete Incrementals newest-to-oldest FIRST, and Base Full LAST so an interrupted deletion
            // never deletes a Full while leaving broken orphaned Incrementals behind.
            var orderedDeletions = setsToDelete
                .OrderBy(m => m.BackupType == BackupType.Full ? 1 : 0)
                .ThenByDescending(m => m.CreatedUtc)
                .ThenByDescending(m => ParseSetSequenceNumber(m.BackupSetId))
                .ToList();

            int deletedCount = 0;
            foreach (var set in orderedDeletions)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (!IsSafeSingleSegmentName(set.BackupSetId))
                {
                    Log.Warning("[RetentionManager] Blocked unsafe BackupSetId '{BackupSetId}' during pruning under '{Root}'", set.BackupSetId, jobRemoteRoot);
                    continue;
                }

                try
                {
                    if (set.IsCompressed)
                    {
                        var archiveName = string.IsNullOrEmpty(set.ArchiveFileName)
                            ? $"{set.BackupSetId}.zip"
                            : set.ArchiveFileName;
                        if (!IsSafeSingleSegmentName(archiveName))
                        {
                            Log.Warning("[RetentionManager] Blocked unsafe ArchiveFileName '{Archive}' during pruning under '{Root}'", archiveName, jobRemoteRoot);
                            continue;
                        }
                        var zipPath = $"{jobRemoteRoot}/{archiveName}";
                        var manifestPath = $"{jobRemoteRoot}/{set.BackupSetId}.manifest.json";
                        await _destination.DeleteFileAsync(zipPath, cancellationToken);
                        if (await _destination.FileExistsAsync(manifestPath, cancellationToken))
                            await _destination.DeleteFileAsync(manifestPath, cancellationToken);
                    }
                    else
                    {
                        var dirPath = $"{jobRemoteRoot}/{set.BackupSetId}";
                        await _destination.DeleteDirectoryAsync(dirPath, true, cancellationToken);
                    }

                    if (_configStore != null && !string.IsNullOrEmpty(_jobId))
                    {
                        _configStore.DeleteLocalManifest(_jobId, set.BackupSetId);
                    }

                    deletedCount++;
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    Log.Warning(ex, "[RetentionManager] Failed to prune backup set '{BackupSetId}' under '{Root}'", set.BackupSetId, jobRemoteRoot);
                }
            }

            return deletedCount;
        }

        private static bool IsSafeSingleSegmentName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return false;
            if (name == "." || name == "..") return false;
            if (name.Contains("/") || name.Contains("\\") || name.Contains("..")) return false;
            return string.Equals(Path.GetFileName(name), name, StringComparison.Ordinal);
        }

        private static int ParseSetSequenceNumber(string backupSetId)
        {
            if (string.IsNullOrEmpty(backupSetId)) return 1;
            var match = System.Text.RegularExpressions.Regex.Match(
                backupSetId,
                @"(?:_|^)\d{8}_\d{6}_(\d+)_(FULL|INCR)$",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (match.Success && int.TryParse(match.Groups[1].Value, out int seq))
                return seq;
            return 1;
        }
    }
}
