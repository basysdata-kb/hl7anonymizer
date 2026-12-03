using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Hl7AnonymizerApp.Anonymization;
using Photino.NET;

namespace Hl7AnonymizerApp;

internal static class Program
{
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };
    private static readonly JsonSerializerOptions PrettyJsonOpts = new(JsonOpts)
    {
        WriteIndented = true
    };

    private sealed record UserSettings(
        bool AnonymizeName = true,
        bool AnonymizeMaidenName = true,
        bool AnonymizeBirthDate = true,
        bool AnonymizeAddress = true,
        bool AnonymizePhone = false,
        bool AnonymizeRequester = false,
        bool AnonymizeCopyTo = false,
        string BinaryMode = "remove"
    );

    private sealed record LoadedItem(
        string Id,
        string FileName,
        string? FullPath,
        string? RelativePath,
        string EncodingName,
        string RawText
    );

    private const string UpdateManifestUrl = "https://github.com/basysdata-kb/hl7anonymizer/releases/latest/download/version.json";
    private const string WebsiteUrl = "https://www.basysdata.ch";
    private const string RepoUrl = "https://github.com/basysdata-kb/hl7anonymizer";

    private static readonly Version AppVersion = Assembly.GetExecutingAssembly().GetName().Version is { } v
        ? new Version(v.Major, v.Minor, Math.Max(0, v.Build))
        : new Version(1, 0, 0);
    private static readonly string AppVersionString = $"{AppVersion.Major}.{AppVersion.Minor}.{AppVersion.Build}";

    private static readonly Dictionary<string, LoadedItem> Items = new(StringComparer.Ordinal);
    private static readonly object ItemsLock = new();

    [STAThread]
    private static void Main(string[] args)
    {
        if (args.Length >= 2 && args[0] == "--self-test" && File.Exists(args[1]))
        {
            var bytes = File.ReadAllBytes(args[1]);
            var (text, enc) = DecodeBytes(bytes);
            var res = Hl7Anonymizer.Anonymize(text, new AnonymizeOptions(AnonymizePhone: true, BinaryMode: BinaryHandlingMode.RemoveSegment));
            Console.WriteLine($"Valid={res.IsValidHl7} Enc={enc} HasPid={res.HasPid} PidCount={res.PidCount} HasBinary={res.HasBinary} BinCount={res.BinaryCount} Entries={res.Entries.Count} OrigLen={text.Length} OutLen={res.AnonymizedText.Length}");
            return;
        }

        var window = new PhotinoWindow()
            .SetTitle($"HL7 Anonymizer v{AppVersionString}")
            .SetUseOsDefaultSize(false)
            .SetMinSize(960, 640)
            .SetSize(1340, 860)
            .Center()
            .SetDevToolsEnabled(true);

        // GTK does not read .ico: Linux uses the PNG, Windows keeps the .ico.
        string iconPath = Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "app.ico" : "anonymizer.png");
        if (File.Exists(iconPath))
        {
            window.SetIconFile(iconPath);
        }

        window.RegisterWebMessageReceivedHandler((sender, rawMsg) =>
        {
            try
            {
                using var doc = JsonDocument.Parse(rawMsg);
                var root = doc.RootElement;
                var type = root.GetProperty("type").GetString() ?? string.Empty;
                var payload = root.TryGetProperty("payload", out var p) ? p : default;

                switch (type)
                {
                    case "APP_READY":
                        Send(window, "APP_INFO", new
                        {
                            version = AppVersionString,
                            defaultOutputMode = "folder",
                            settings = LoadSettings()
                        });
                        _ = Task.Run(() => CheckForUpdateAsync(window));
                        break;

                    case "INSTALL_UPDATE":
                    {
                        var url = payload.TryGetProperty("url", out var uEl) ? uEl.GetString() : null;
                        _ = Task.Run(() => DownloadAndApplyUpdateAsync(window, url));
                        break;
                    }

                    case "PICK_FILES":
                    {
                        var files = window.ShowOpenFile(
                            "Select HL7 files",
                            multiSelect: true,
                            filters: [("HL7 / Text", ["hl7", "txt"]), ("All files", ["*"])]
                        );
                        if (files.Length > 0)
                        {
                            var options = ParseOptions(payload);
                            var analyzed = files.Select(f => LoadFromDisk(f, Path.GetDirectoryName(f)!, options)).ToList();
                            Send(window, "ITEMS_ADDED", new { items = analyzed });
                        }
                        break;
                    }

                    case "PICK_FOLDER":
                    {
                        var folders = window.ShowOpenFolder("Select folder with HL7 files", multiSelect: false);
                        if (folders.Length > 0 && Directory.Exists(folders[0]))
                        {
                            var rootDir = folders[0];
                            var options = ParseOptions(payload);
                            var extensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".hl7", ".txt" };
                            var files = Directory.EnumerateFiles(rootDir, "*", SearchOption.AllDirectories)
                                .Where(f => extensions.Contains(Path.GetExtension(f)))
                                .ToList();

                            var analyzed = files.Select(f => LoadFromDisk(f, rootDir, options)).ToList();
                            Send(window, "ITEMS_ADDED", new { items = analyzed, sourceFolder = rootDir });
                        }
                        break;
                    }

                    case "PICK_OUTPUT_FOLDER":
                    {
                        var folders = window.ShowOpenFolder("Select output folder for anonymized HL7 files", multiSelect: false);
                        if (folders.Length > 0)
                        {
                            Send(window, "OUTPUT_FOLDER_SELECTED", new { path = folders[0] });
                        }
                        break;
                    }

                    case "ADD_DROPPED_FILES":
                    {
                        var options = ParseOptions(payload);
                        var analyzed = new List<object>();
                        if (payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty("files", out var filesEl))
                        {
                            foreach (var f in filesEl.EnumerateArray())
                            {
                                var name = f.GetProperty("name").GetString() ?? "untitled.hl7";
                                var b64 = f.GetProperty("base64").GetString() ?? "";
                                var bytes = Convert.FromBase64String(b64);
                                var (text, encName) = DecodeBytes(bytes);
                                var id = Guid.NewGuid().ToString("N")[..12];
                                var item = new LoadedItem(id, name, null, name, encName, text);
                                lock (ItemsLock) Items[id] = item;
                                analyzed.Add(BuildItemDto(item, options));
                            }
                        }
                        Send(window, "ITEMS_ADDED", new { items = analyzed });
                        break;
                    }

                    case "ADD_DEMO":
                    {
                        var options = ParseOptions(payload);
                        const string demoHl7 =
                            "MSH|^~\\&|DEMO_HIS|DEMO_HOSP|DEMO_LIS|DEMO_LAB|20261125101500||OML^O21|MSG0001|P|2.5\r" +
                            "PID|1||10023456^^^DEMO_HIS^MR||Muster^Anna^Maria||19780412|F|||Bahnhofstrasse 42^^Bern^^3011^CH||031 555 12 34\r" +
                            "PV1|1|O|GYN-AMB||||12345^Keller^Hans^Dr. med.\r" +
                            "ORC|NW|ORD-2026-8812|||CM||||20261125101400|||12345^Keller^Hans\r" +
                            "OBR|1|ORD-2026-8812||HIST^Histology Biopsy^L|||20261125101000|||||||Cervical Biopsy";
                        var id = Guid.NewGuid().ToString("N")[..12];
                        var item = new LoadedItem(id, "Muster_Anna_Demo.hl7", null, "Muster_Anna_Demo.hl7", "UTF-8", demoHl7);
                        lock (ItemsLock) Items[id] = item;
                        Send(window, "ITEMS_ADDED", new { items = new[] { BuildItemDto(item, options) } });
                        break;
                    }

                    case "REANALYZE_ALL":
                    {
                        var settings = ParseUserSettings(payload);
                        SaveSettings(settings);
                        var options = ToAnonymizeOptions(settings);
                        List<LoadedItem> snapshot;
                        lock (ItemsLock) snapshot = [.. Items.Values];
                        var updated = snapshot.Select(it => BuildItemDto(it, options)).ToList();
                        Send(window, "ITEMS_UPDATED", new { items = updated });
                        break;
                    }

                    case "REMOVE_ITEM":
                    {
                        var id = payload.GetProperty("id").GetString() ?? "";
                        lock (ItemsLock) Items.Remove(id);
                        break;
                    }

                    case "CLEAR_ITEMS":
                    {
                        lock (ItemsLock) Items.Clear();
                        break;
                    }

                    case "EXECUTE_ANONYMIZE":
                    {
                        var mode = payload.GetProperty("mode").GetString() ?? "folder"; // "overwrite" | "folder"
                        var outputFolder = payload.TryGetProperty("outputFolder", out var ofEl) ? ofEl.GetString() : null;
                        var options = ParseOptions(payload);

                        var ids = payload.TryGetProperty("ids", out var idsEl)
                            ? idsEl.EnumerateArray().Select(x => x.GetString() ?? "").ToHashSet()
                            : null;

                        if (mode == "folder" && string.IsNullOrWhiteSpace(outputFolder))
                        {
                            Send(window, "EXECUTE_ERROR", new { message = "Please select an output folder first." });
                            break;
                        }

                        List<LoadedItem> targets;
                        lock (ItemsLock)
                        {
                            targets = Items.Values
                                .Where(it => ids is null || ids.Contains(it.Id))
                                .ToList();
                        }

                        var results = new List<object>();
                        int written = 0, skipped = 0, errors = 0;

                        foreach (var item in targets)
                        {
                            var res = Hl7Anonymizer.Anonymize(item.RawText, options);
                            if (!res.IsValidHl7 || res.Entries.Count == 0)
                            {
                                skipped++;
                                var reason = !res.IsValidHl7
                                    ? "Not a valid HL7 message"
                                    : (!res.HasPid && !res.HasBinary ? "No PID segment & no binary data" : "No fields to anonymize");
                                results.Add(new { id = item.Id, status = "skipped", reason });
                                continue;
                            }

                            string? destPath = null;
                            if (mode == "overwrite")
                            {
                                if (string.IsNullOrWhiteSpace(item.FullPath))
                                {
                                    skipped++;
                                    results.Add(new { id = item.Id, status = "skipped", reason = "Dropped file has no original path — please select an output folder or load via the file dialog" });
                                    continue;
                                }
                                destPath = item.FullPath;
                            }
                            else
                            {
                                var rel = item.RelativePath ?? item.FileName;
                                destPath = Path.Combine(outputFolder!, rel);
                                Directory.CreateDirectory(Path.GetDirectoryName(destPath)!);
                            }

                            try
                            {
                                var enc = EncodingFromName(item.EncodingName);
                                File.WriteAllText(destPath, res.AnonymizedText, enc);
                                written++;
                                results.Add(new { id = item.Id, status = "done", destPath, replacedCount = res.Entries.Count });
                            }
                            catch (Exception ex)
                            {
                                errors++;
                                results.Add(new { id = item.Id, status = "error", reason = ex.Message });
                            }
                        }

                        Send(window, "EXECUTE_DONE", new { written, skipped, errors, results });
                        break;
                    }

                    case "OPEN_WEBSITE":
                        OpenExternalUrl(WebsiteUrl);
                        break;

                    case "OPEN_REPO":
                        OpenExternalUrl(RepoUrl);
                        break;
                }
            }
            catch (Exception ex)
            {
                Send(window, "EXECUTE_ERROR", new { message = ex.Message });
            }
        });

        // Packaged build (wwwroot next to the binary) first; dev run (bin/<cfg>/<tfm>) falls back to the source wwwroot.
        string packedIndex = Path.Combine(AppContext.BaseDirectory, "wwwroot", "index.html");
        string devIndex = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "wwwroot", "index.html"));
        string indexPath = File.Exists(packedIndex) ? packedIndex : devIndex;

        window.Load(indexPath);
        window.WaitForClose();
    }

    private static void OpenExternalUrl(string url)
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
            else if (OperatingSystem.IsMacOS())
            {
                Process.Start(new ProcessStartInfo("open", url) { UseShellExecute = false });
            }
            else
            {
                Process.Start(new ProcessStartInfo("xdg-open", url) { UseShellExecute = false });
            }
        }
        catch
        {
            // Ignore browser-launch failures in restricted environments.
        }
    }

    private static object LoadFromDisk(string filePath, string rootDir, AnonymizeOptions options)
    {
        var bytes = File.ReadAllBytes(filePath);
        var (text, encName) = DecodeBytes(bytes);
        var id = Guid.NewGuid().ToString("N")[..12];
        var rel = Path.GetRelativePath(rootDir, filePath);
        if (rel == "." || string.IsNullOrWhiteSpace(rel)) rel = Path.GetFileName(filePath);
        var item = new LoadedItem(id, Path.GetFileName(filePath), filePath, rel, encName, text);
        lock (ItemsLock) Items[id] = item;
        return BuildItemDto(item, options);
    }

    private static object BuildItemDto(LoadedItem item, AnonymizeOptions options)
    {
        var res = Hl7Anonymizer.Anonymize(item.RawText, options);
        return new
        {
            id = item.Id,
            fileName = item.FileName,
            fullPath = item.FullPath,
            relativePath = item.RelativePath,
            encoding = item.EncodingName,
            isValidHl7 = res.IsValidHl7,
            hasPid = res.HasPid,
            pidCount = res.PidCount,
            hasBinary = res.HasBinary,
            binaryCount = res.BinaryCount,
            messageType = res.MessageType,
            controlId = res.ControlId,
            rawText = item.RawText,
            anonymizedText = res.AnonymizedText,
            entries = res.Entries.Select(e => new { path = e.Path, realValue = e.RealValue, fakeValue = e.FakeValue }).ToList()
        };
    }

    private static AnonymizeOptions ParseOptions(JsonElement payload) =>
        ToAnonymizeOptions(ParseUserSettings(payload));

    private static UserSettings ParseUserSettings(JsonElement payload)
    {
        if (payload.ValueKind != JsonValueKind.Object || !payload.TryGetProperty("options", out var opt))
            return new UserSettings();

        bool GetBool(string name, bool def) =>
            opt.TryGetProperty(name, out var el) && el.ValueKind is JsonValueKind.True or JsonValueKind.False
                ? el.GetBoolean()
                : def;

        var binaryModeStr = opt.TryGetProperty("binaryMode", out var bmEl) ? bmEl.GetString() : "remove";

        return new UserSettings(
            AnonymizeName: GetBool("anonymizeName", true),
            AnonymizeMaidenName: GetBool("anonymizeMaidenName", true),
            AnonymizeBirthDate: GetBool("anonymizeBirthDate", true),
            AnonymizeAddress: GetBool("anonymizeAddress", true),
            AnonymizePhone: GetBool("anonymizePhone", false),
            AnonymizeRequester: GetBool("anonymizeRequester", false),
            AnonymizeCopyTo: GetBool("anonymizeCopyTo", false),
            BinaryMode: NormalizeBinaryMode(binaryModeStr)
        );
    }

    private static AnonymizeOptions ToAnonymizeOptions(UserSettings s)
    {
        var binaryMode = s.BinaryMode switch
        {
            "keep" => BinaryHandlingMode.Keep,
            "placeholder" => BinaryHandlingMode.ReplacePlaceholder,
            _ => BinaryHandlingMode.RemoveSegment
        };

        return new AnonymizeOptions(
            AnonymizeName: s.AnonymizeName,
            AnonymizeMaidenName: s.AnonymizeMaidenName,
            AnonymizeBirthDate: s.AnonymizeBirthDate,
            AnonymizeAddress: s.AnonymizeAddress,
            AnonymizePhone: s.AnonymizePhone,
            AnonymizeRequester: s.AnonymizeRequester,
            AnonymizeCopyTo: s.AnonymizeCopyTo,
            BinaryMode: binaryMode
        );
    }

    private static string NormalizeBinaryMode(string? mode) => mode switch
    {
        "keep" => "keep",
        "placeholder" => "placeholder",
        _ => "remove"
    };

    private static string GetSettingsPath()
    {
        var baseDir = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(baseDir))
        {
            baseDir = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        }
        // Linux: $XDG_DATA_HOME (or ~/.local/share) is what LocalApplicationData resolves to; never write next to the (read-only) AppImage.
        var appDir = OperatingSystem.IsWindows() ? "Hl7AnonymizerApp" : "hl7anonymizer";
        return Path.Combine(baseDir, appDir, "settings.json");
    }

    private static UserSettings LoadSettings()
    {
        try
        {
            var path = GetSettingsPath();
            if (!File.Exists(path)) return new UserSettings();
            var json = File.ReadAllText(path, Encoding.UTF8);
            var loaded = JsonSerializer.Deserialize<UserSettings>(json, JsonOpts);
            if (loaded is null) return new UserSettings();
            return loaded with { BinaryMode = NormalizeBinaryMode(loaded.BinaryMode) };
        }
        catch
        {
            return new UserSettings();
        }
    }

    private static void SaveSettings(UserSettings settings)
    {
        try
        {
            var path = GetSettingsPath();
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
            var normalized = settings with { BinaryMode = NormalizeBinaryMode(settings.BinaryMode) };
            var json = JsonSerializer.Serialize(normalized, PrettyJsonOpts);
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, json, StrictUtf8);
            File.Move(tmp, path, overwrite: true);
        }
        catch
        {
            // Ignore persistence errors (e.g. read-only profile)
        }
    }

    private static (string Text, string EncodingName) DecodeBytes(byte[] bytes)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return (Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3), "UTF-8-BOM");

        try
        {
            return (StrictUtf8.GetString(bytes), "UTF-8");
        }
        catch (DecoderFallbackException)
        {
            return (Encoding.Latin1.GetString(bytes), "ISO-8859-1");
        }
    }

    private static Encoding EncodingFromName(string name) => name switch
    {
        "UTF-8-BOM" => Encoding.UTF8,
        "ISO-8859-1" => Encoding.Latin1,
        _ => StrictUtf8
    };

    private static void Send(PhotinoWindow window, string type, object payload)
    {
        var json = JsonSerializer.Serialize(new { type, payload }, JsonOpts);
        window.SendWebMessage(json);
    }

    private static async Task CheckForUpdateAsync(PhotinoWindow window)
    {
        // The self-updater replaces the .exe via cmd.exe: Windows only. On Linux a new AppImage is downloaded manually.
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(4) };
            var jsonText = await http.GetStringAsync(UpdateManifestUrl);

            if (string.IsNullOrWhiteSpace(jsonText)) return;
            using var doc = JsonDocument.Parse(jsonText);
            var remoteVerStr = doc.RootElement.TryGetProperty("version", out var vEl) ? vEl.GetString() : null;
            var downloadUrl = doc.RootElement.TryGetProperty("url", out var uEl) ? uEl.GetString() : null;
            if (string.IsNullOrWhiteSpace(remoteVerStr) || !Version.TryParse(remoteVerStr, out var remoteVer)) return;

            if (remoteVer > AppVersion)
            {
                Send(window, "UPDATE_AVAILABLE", new { version = remoteVerStr, url = downloadUrl });
            }
        }
        catch
        {
            // Offline or unreachable — silently ignore
        }
    }

    private static async Task DownloadAndApplyUpdateAsync(PhotinoWindow window, string? downloadUrl)
    {
        if (!OperatingSystem.IsWindows())
        {
            Send(window, "UPDATE_ERROR", new { message = "Updates: please download the latest AppImage manually." });
            return;
        }
        try
        {
            var currentExe = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(currentExe) || !currentExe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                Send(window, "UPDATE_ERROR", new { message = "Auto-update is only available in the packaged .exe." });
                return;
            }

            if (string.IsNullOrWhiteSpace(downloadUrl))
            {
                Send(window, "UPDATE_ERROR", new { message = "No download URL found in the update manifest." });
                return;
            }

            var tempNew = currentExe + ".new";
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(45) };
            var bytes = await http.GetByteArrayAsync(downloadUrl);
            await File.WriteAllBytesAsync(tempNew, bytes);

            var pid = Environment.ProcessId;
            var batPath = Path.Combine(Path.GetTempPath(), $"hl7anon-update-{pid}.cmd");
            var script = $"""
                @echo off
                :waitloop
                tasklist /FI "PID eq {pid}" 2>NUL | find /I "{pid}" >NUL
                if "%ERRORLEVEL%"=="0" (
                    timeout /t 1 /nobreak >NUL
                    goto waitloop
                )
                move /Y "{tempNew}" "{currentExe}" >NUL
                start "" "{currentExe}"
                del "%~f0"
                """;
            await File.WriteAllTextAsync(batPath, script, Encoding.ASCII);

            Process.Start(new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c \"{batPath}\"",
                CreateNoWindow = true,
                UseShellExecute = false
            });

            window.Close();
        }
        catch (Exception ex)
        {
            Send(window, "UPDATE_ERROR", new { message = $"Update failed: {ex.Message}" });
        }
    }
}
