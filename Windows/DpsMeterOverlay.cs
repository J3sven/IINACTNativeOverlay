using System.Globalization;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Interface.Utility;
using Newtonsoft.Json.Linq;

namespace IINACTNativeOverlay.Windows;

internal sealed class DpsMeterOverlay : IDisposable
{
    private const string WindowName = "IINACT Native DPS Meter##IINACTNativeOverlay";
    private const float MinWidth = 300f;
    private const float DefaultWidth = 390f;

    private static readonly Vector4 PanelTop = new(0.055f, 0.068f, 0.078f, 0.94f);
    private static readonly Vector4 PanelBorder = new(0.45f, 0.55f, 0.64f, 0.26f);
    private static readonly Vector4 RowBg = new(0.12f, 0.145f, 0.165f, 0.48f);
    private static readonly Vector4 RowAltBg = new(0.10f, 0.118f, 0.135f, 0.38f);
    private static readonly Vector4 BarBg = new(0.02f, 0.025f, 0.030f, 0.62f);
    private static readonly Vector4 BarFill = new(0.18f, 0.55f, 0.78f, 0.82f);
    private static readonly Vector4 TextPrimary = new(0.93f, 0.96f, 0.98f, 1.00f);
    private static readonly Vector4 TextSecondary = new(0.64f, 0.70f, 0.74f, 1.00f);
    private static readonly Vector4 TextMuted = new(0.43f, 0.50f, 0.55f, 1.00f);
    private static readonly Vector4 LiveGreen = new(0.32f, 0.86f, 0.53f, 1.00f);
    private static readonly Vector4 EndedGrey = new(0.52f, 0.58f, 0.62f, 1.00f);
    private static readonly Vector4 DeathRed = new(0.95f, 0.36f, 0.34f, 1.00f);
    private static readonly Vector2 ClassIconGridSize = new(11, 6);

    private static readonly IReadOnlyDictionary<uint, Vector4> JobBarColors = new Dictionary<uint, Vector4>
    {
        [1] = Rgb(21, 28, 100), [19] = Rgb(21, 28, 100),
        [3] = Rgb(153, 23, 23), [21] = Rgb(153, 23, 23),
        [32] = Rgb(136, 14, 79), [37] = Rgb(78, 52, 46),
        [6] = Rgb(117, 117, 117), [24] = Rgb(117, 117, 117),
        [28] = Rgb(121, 134, 203), [33] = Rgb(121, 85, 72), [40] = Rgb(79, 195, 247),
        [2] = Rgb(255, 152, 0), [20] = Rgb(255, 152, 0),
        [4] = Rgb(63, 81, 181), [22] = Rgb(63, 81, 181),
        [29] = Rgb(211, 47, 47), [30] = Rgb(211, 47, 47),
        [34] = Rgb(255, 202, 40), [39] = Rgb(254, 179, 0), [41] = Rgb(216, 67, 21),
        [5] = Rgb(158, 157, 36), [23] = Rgb(158, 157, 36),
        [31] = Rgb(0, 151, 167), [38] = Rgb(244, 143, 177),
        [7] = Rgb(126, 87, 194), [25] = Rgb(126, 87, 194),
        [26] = Rgb(46, 125, 50), [27] = Rgb(46, 125, 50),
        [35] = Rgb(233, 30, 99), [36] = Rgb(0, 185, 247), [42] = Rgb(253, 216, 53),
    };

    private static readonly IReadOnlyDictionary<uint, Vector2> JobIconCells = new Dictionary<uint, Vector2>
    {
        [1] = new(0, 0), [3] = new(1, 0), [2] = new(2, 0), [4] = new(3, 0), [29] = new(4, 0),
        [5] = new(5, 0), [7] = new(6, 0), [26] = new(7, 0), [6] = new(9, 0),
        [19] = new(0, 1), [21] = new(1, 1), [20] = new(2, 1), [22] = new(3, 1),
        [30] = new(4, 1), [23] = new(5, 1), [25] = new(6, 1), [27] = new(7, 1),
        [28] = new(8, 1), [24] = new(9, 1),
        [32] = new(0, 2), [31] = new(1, 2), [33] = new(2, 2), [34] = new(3, 2),
        [35] = new(4, 2), [36] = new(5, 2), [37] = new(6, 2), [38] = new(7, 2),
        [39] = new(8, 2), [40] = new(9, 2), [41] = new(3, 5), [42] = new(4, 5),
    };

    private readonly Plugin plugin;
    private readonly ISharedImmediateTexture? classIconsTexture;
    private readonly Dictionary<string, uint> encounterJobCache = new(StringComparer.OrdinalIgnoreCase);
    private DpsSnapshot? snapshot;
    private string? currentZone;
    private string? playerName;
    private double lastDurationSeconds;

    internal int CombatDataEvents { get; private set; }
    internal int ParsedCombatDataEvents { get; private set; }
    internal DateTime? LastCombatDataAt { get; private set; }
    internal string Status { get; private set; } = "Waiting for IINACT combat data";
    internal int CurrentRowCount => snapshot?.Rows.Count ?? 0;
    internal bool HasSnapshot => snapshot is not null;
    internal bool SnapshotActive => snapshot?.IsActive == true;

    public DpsMeterOverlay(Plugin plugin)
    {
        this.plugin = plugin;
        var iconPath = Path.Combine(plugin.PluginInterface.AssemblyLocation.Directory!.FullName, "Assets", "classes.png");
        if (File.Exists(iconPath))
            classIconsTexture = plugin.TextureProvider.GetFromFile(iconPath);
    }

    public void Dispose()
    {
    }

    public void ReceiveIinactEvent(JObject data)
    {
        if (string.Equals(Text(data["type"]), "broadcast", StringComparison.OrdinalIgnoreCase))
        {
            ReceiveLegacyBroadcast(data);
            return;
        }

        switch (Text(data["type"]))
        {
            case "CombatData":
                ReceiveCombatData(data);
                break;
            case "ChangeZone":
                currentZone = Text(data["zoneName"]);
                encounterJobCache.Clear();
                snapshot = null;
                lastDurationSeconds = 0;
                break;
            case "ChangePrimaryPlayer":
                playerName = Text(data["charName"]);
                break;
        }
    }

    private void ReceiveLegacyBroadcast(JObject data)
    {
        switch (Text(data["msgtype"]))
        {
            case "CombatData":
                if (AsObject(data["msg"]) is JObject combatData)
                    ReceiveCombatData(combatData);
                else
                    Status = "CombatData event did not contain a JSON object payload";
                break;
            case "ChangeZone":
                if (AsObject(data["msg"]) is JObject zoneData)
                    ReceiveChangeZone(zoneData);
                break;
            case "SendCharName":
                if (AsObject(data["msg"]) is JObject playerData)
                    ReceivePrimaryPlayer(playerData);
                break;
        }
    }

    private void ReceiveChangeZone(JObject data)
    {
        currentZone = Text(data["zoneName"]);
        encounterJobCache.Clear();
        snapshot = null;
        Status = "Waiting for IINACT combat data";
        lastDurationSeconds = 0;
    }

    private void ReceivePrimaryPlayer(JObject data)
    {
        playerName = Text(data["charName"]);
    }

    public void Draw()
    {
        var config = plugin.Configuration;
        if (!config.ShowDpsMeter)
            return;

        config.MaxRows = Math.Clamp(config.MaxRows, 1, 24);
        config.Opacity = Math.Clamp(config.Opacity, 0.15f, 1f);

        UpdateJobCacheFromDalamud();
        if (config.HideOutOfCombat && snapshot is not null && !snapshot.IsActive)
        {
            Status = "Meter hidden because the encounter is inactive";
            return;
        }

        var flags = ImGuiWindowFlags.NoScrollbar
                    | ImGuiWindowFlags.NoScrollWithMouse
                    | ImGuiWindowFlags.NoCollapse
                    | ImGuiWindowFlags.NoDocking
                    | ImGuiWindowFlags.NoFocusOnAppearing
                    | ImGuiWindowFlags.NoTitleBar
                    | ImGuiWindowFlags.NoBackground;

        if (config.Locked)
            flags |= ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoMove;
        if (config.ClickThrough)
            flags |= ImGuiWindowFlags.NoInputs;

        var visible = true;
        ImGui.SetNextWindowSize(new Vector2(DefaultWidth * ImGuiHelpers.GlobalScale, 0), ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowSizeConstraints(
            new Vector2(MinWidth * ImGuiHelpers.GlobalScale, 0),
            new Vector2(float.MaxValue, float.MaxValue));

        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, 7 * ImGuiHelpers.GlobalScale);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0);

        if (!ImGui.Begin(WindowName, ref visible, flags))
        {
            ImGui.End();
            ImGui.PopStyleVar(3);
            SaveVisibilityIfChanged(visible);
            return;
        }

        if (snapshot is null || snapshot.Rows.Count == 0)
            DrawEmptyState(config.Opacity);
        else
            DrawStyledMeter(snapshot, config.Opacity);

        ImGui.End();
        ImGui.PopStyleVar(3);
        SaveVisibilityIfChanged(visible);
    }

    private void ReceiveCombatData(JObject data)
    {
        CombatDataEvents++;
        LastCombatDataAt = DateTime.Now;

        var payload = FindCombatDataPayload(data);
        if (payload is null)
        {
            Status = $"CombatData missing Encounter or Combatant payload. Keys: {DescribeKeys(data)}";
            return;
        }

        var encounter = AsObject(payload["Encounter"] ?? payload["encounter"]);
        var combatants = AsObject(payload["Combatant"] ?? payload["combatant"] ?? payload["combatants"]);
        if (encounter is null || combatants is null)
        {
            Status = $"CombatData missing Encounter or Combatant payload. Keys: {DescribeKeys(payload)}";
            return;
        }

        var duration = ParseDuration(Text(encounter["duration"]) ?? Text(encounter["DURATION"]));
        if (duration.TotalSeconds + 1 < lastDurationSeconds)
            encounterJobCache.Clear();
        lastDurationSeconds = duration.TotalSeconds;

        var rows = combatants.Properties()
                             .Select(property => ToRow(property.Name, property.Value as JObject))
                             .Where(row => row is not null && row.Damage > 0)
                             .Select(row => row!)
                             .OrderByDescending(row => row.EncounterDps)
                             .ThenByDescending(row => row.Damage)
                             .Take(plugin.Configuration.MaxRows)
                             .ToList();

        var contentName = GetContentName(encounter);
        var targetName = GetTargetName(encounter);
        ParsedCombatDataEvents++;
        Status = rows.Count == 0
            ? "CombatData parsed, but no damage rows are available yet"
            : $"Showing {rows.Count} damage row{(rows.Count == 1 ? string.Empty : "s")}";
        snapshot = new DpsSnapshot(
            contentName,
            targetName,
            string.Equals(Text(data["isActive"]), "true", StringComparison.OrdinalIgnoreCase),
            duration,
            Number(encounter["encdps"]) ?? Number(encounter["ENCDPS"]) ?? 0,
            rows);
    }

    private static JObject? FindCombatDataPayload(JObject data, int depth = 0)
    {
        if (depth > 4)
            return null;

        if ((data["Encounter"] is not null || data["encounter"] is not null)
            && (data["Combatant"] is not null || data["combatant"] is not null || data["combatants"] is not null))
            return data;

        foreach (var propertyName in new[] { "msg", "data", "payload", "detail", "event", "Event", "args" })
        {
            if (AsObject(data[propertyName]) is { } nested
                && FindCombatDataPayload(nested, depth + 1) is { } payload)
                return payload;
        }

        foreach (var property in data.Properties())
        {
            if (AsObject(property.Value) is { } nested
                && FindCombatDataPayload(nested, depth + 1) is { } payload)
                return payload;
        }

        return null;
    }

    private DpsRow? ToRow(string key, JObject? data)
    {
        if (data is null)
            return null;

        var name = Text(data["name"]) ?? key;
        var damage = (long)(Number(data["damage"]) ?? Number(data["DAMAGE"]) ?? 0);
        var dps = Number(data["encdps"]) ?? Number(data["ENCDPS"]) ?? Number(data["dps"]) ?? 0;
        var damagePercent = Text(data["damage%"]) ?? Text(data["Damage%"]) ?? "0%";
        if (!damagePercent.Contains('%'))
            damagePercent += "%";
        var deaths = (int)(Number(data["deaths"]) ?? 0);

        return new DpsRow(
            name,
            damage,
            dps,
            damagePercent,
            deaths,
            FindJobId(name),
            NamesEqual(name, playerName));
    }

    private void SaveVisibilityIfChanged(bool visible)
    {
        if (plugin.Configuration.ShowDpsMeter == visible)
            return;

        plugin.Configuration.ShowDpsMeter = visible;
        plugin.Configuration.Save();
    }

    private static void DrawEmptyState(float opacity)
    {
        var scale = ImGuiHelpers.GlobalScale;
        var width = Math.Max(ImGui.GetContentRegionAvail().X, MinWidth * scale);
        var height = 78 * scale;
        var pos = ImGui.GetCursorScreenPos();
        var drawList = ImGui.GetWindowDrawList();

        DrawPanel(drawList, pos, new Vector2(width, height), 7 * scale, opacity);
        DrawText(drawList, pos + new Vector2(16 * scale, 18 * scale), "DPS Meter", TextSecondary, opacity);
        DrawText(drawList, pos + new Vector2(16 * scale, 42 * scale), "Waiting for IINACT combat data", TextPrimary, opacity);

        ImGui.Dummy(new Vector2(width, height));
    }

    private void DrawStyledMeter(DpsSnapshot snapshot, float opacity)
    {
        var scale = ImGuiHelpers.GlobalScale;
        var width = Math.Max(ImGui.GetContentRegionAvail().X, MinWidth * scale);
        var rowHeight = 30 * scale;
        var headerHeight = 84 * scale;
        var footerHeight = 8 * scale;
        var height = headerHeight + snapshot.Rows.Count * rowHeight + footerHeight;
        var pos = ImGui.GetCursorScreenPos();
        var drawList = ImGui.GetWindowDrawList();
        var rounding = 7 * scale;
        var pad = 14 * scale;
        var maxDamage = Math.Max(1, snapshot.Rows.Max(row => row.Damage));

        DrawPanel(drawList, pos, new Vector2(width, height), rounding, opacity);
        DrawHeader(drawList, pos, width, headerHeight, pad, scale, snapshot, opacity);

        for (var i = 0; i < snapshot.Rows.Count; i++)
            DrawRow(drawList, pos + new Vector2(0, headerHeight + i * rowHeight), width, rowHeight, scale,
                    snapshot.Rows[i], i, maxDamage, opacity);

        ImGui.Dummy(new Vector2(width, height));
    }

    private static void DrawPanel(ImDrawListPtr drawList, Vector2 pos, Vector2 size, float rounding, float opacity)
    {
        drawList.AddRectFilled(pos, pos + size, Color(WithOpacity(PanelTop, opacity)), rounding);
        drawList.AddRect(pos, pos + size, Color(WithOpacity(PanelBorder, opacity)), rounding,
                         ImDrawFlags.RoundCornersAll, 1.0f);
    }

    private static void DrawHeader(ImDrawListPtr drawList, Vector2 pos, float width, float height, float pad,
                                   float scale, DpsSnapshot snapshot, float opacity)
    {
        var accentColor = snapshot.IsActive ? LiveGreen : EndedGrey;
        var title = ShortenText(snapshot.ContentName, width - (pad * 2) - 110 * scale);
        var target = ShortenText(snapshot.TargetName, width - (pad * 2) - 110 * scale);
        var status = snapshot.IsActive ? "LIVE" : "ENDED";
        var raidDps = FormatNumber(snapshot.EncounterDps);

        drawList.AddRectFilled(pos + new Vector2(0, height - 1 * scale),
                               pos + new Vector2(width, height),
                               Color(WithOpacity(new Vector4(1f, 1f, 1f, 0.10f), opacity)));
        drawList.AddRectFilled(pos, pos + new Vector2(4 * scale, height), Color(WithOpacity(accentColor, opacity)),
                               7 * scale, ImDrawFlags.RoundCornersLeft);

        DrawText(drawList, pos + new Vector2(pad, 11 * scale), title, TextSecondary, opacity);
        DrawText(drawList, pos + new Vector2(pad, 31 * scale), target, TextPrimary, opacity);
        DrawText(drawList, pos + new Vector2(pad, 50 * scale), status, accentColor, opacity);

        DrawTextRight(drawList, pos + new Vector2(width - pad, 11 * scale), "Raid DPS", TextMuted, opacity);
        DrawTextRight(drawList, pos + new Vector2(width - pad, 31 * scale), raidDps, TextPrimary, opacity);
        DrawTextRight(drawList, pos + new Vector2(width - pad, 50 * scale), FormatDuration(snapshot.Duration), TextMuted, opacity);

        DrawColumnLabels(drawList, pos, width, height, scale, opacity);
    }

    private static void DrawColumnLabels(ImDrawListPtr drawList, Vector2 pos, float width, float height,
                                         float scale, float opacity)
    {
        var rowLeft = pos.X + 7 * scale;
        var rowWidth = width - 14 * scale;
        var innerPad = 9 * scale;
        var iconWidth = 26 * scale;
        var percentWidth = 44 * scale;
        var damageWidth = 82 * scale;
        var dpsWidth = 76 * scale;
        var rightEdge = rowLeft + rowWidth - innerPad;
        var percentRight = rightEdge;
        var damageRight = percentRight - percentWidth;
        var dpsRight = damageRight - damageWidth;
        var nameStart = rowLeft + innerPad + iconWidth;
        var labelY = pos.Y + height - 18 * scale;

        drawList.AddRectFilled(pos + new Vector2(0, height - 25 * scale),
                               pos + new Vector2(width, height - 24 * scale),
                               Color(WithOpacity(new Vector4(1f, 1f, 1f, 0.06f), opacity)));
        DrawText(drawList, new Vector2(nameStart, labelY), "Name", TextMuted, opacity);
        DrawTextRight(drawList, new Vector2(dpsRight, labelY), "DPS", TextMuted, opacity);
        DrawTextRight(drawList, new Vector2(damageRight, labelY), "Damage", TextMuted, opacity);
        DrawTextRight(drawList, new Vector2(percentRight, labelY), "%", TextMuted, opacity);
    }

    private void DrawRow(ImDrawListPtr drawList, Vector2 pos, float width, float height, float scale,
                         DpsRow row, int index, long maxDamage, float opacity)
    {
        var rowPos = pos + new Vector2(7 * scale, 2 * scale);
        var rowSize = new Vector2(width - 14 * scale, height - 3 * scale);
        var innerPad = 9 * scale;
        var iconWidth = 26 * scale;
        var percentWidth = 44 * scale;
        var damageWidth = 82 * scale;
        var dpsWidth = 76 * scale;
        var rightEdge = rowPos.X + rowSize.X - innerPad;
        var percentRight = rightEdge;
        var damageRight = percentRight - percentWidth;
        var dpsRight = damageRight - damageWidth;
        var dpsLeft = dpsRight - dpsWidth;
        var nameStart = rowPos.X + innerPad + iconWidth;
        var deathText = row.Deaths > 0 ? $"x{row.Deaths}" : string.Empty;
        var deathWidth = string.IsNullOrEmpty(deathText) ? 0 : ImGui.CalcTextSize(deathText).X + 6 * scale;
        var nameWidth = Math.Max(24 * scale, dpsLeft - nameStart - deathWidth - 8 * scale);
        var progress = Math.Clamp(row.Damage / (float)maxDamage, 0f, 1f);
        var rowBg = index % 2 == 0 ? RowBg : RowAltBg;
        var barColor = row.JobId is { } jobId && JobBarColors.TryGetValue(jobId, out var jobColor)
            ? jobColor
            : Lerp(new Vector4(0.13f, 0.34f, 0.48f, 0.92f), BarFill, progress);
        var name = ShortenText(row.Name, nameWidth);
        var rank = (index + 1).ToString(CultureInfo.CurrentCulture);
        var dps = FormatNumber(row.EncounterDps);
        var damage = FormatNumber(row.Damage);

        drawList.AddRectFilled(rowPos, rowPos + rowSize, Color(WithOpacity(rowBg, opacity)), 3 * scale);
        drawList.AddRectFilled(rowPos, rowPos + rowSize, Color(WithOpacity(BarBg, opacity)), 3 * scale);
        drawList.AddRectFilled(rowPos, rowPos + new Vector2(rowSize.X * progress, rowSize.Y), Color(barColor), 3 * scale);
        if (progress > 0.01f && progress < 0.99f)
        {
            drawList.AddRectFilled(rowPos + new Vector2(rowSize.X * progress, 0),
                                   rowPos + new Vector2(rowSize.X * progress + 1 * scale, rowSize.Y),
                                   Color(new Vector4(1f, 1f, 1f, 0.16f)));
        }

        var textY = rowPos.Y + (rowSize.Y - ImGui.GetTextLineHeight()) * 0.5f;
        if (!TryDrawJobIcon(drawList, row.JobId, rowPos + new Vector2(innerPad, 3 * scale), 21 * scale))
            DrawText(drawList, new Vector2(rowPos.X + innerPad, textY), rank, TextMuted, opacity);
        DrawText(drawList, new Vector2(nameStart, textY), name, TextPrimary, opacity);

        if (!string.IsNullOrEmpty(deathText))
            DrawText(drawList, new Vector2(nameStart + ImGui.CalcTextSize(name).X + 5 * scale, textY),
                     deathText, DeathRed, opacity);

        DrawTextRight(drawList, new Vector2(dpsRight, textY), dps, TextPrimary, opacity);
        DrawTextRight(drawList, new Vector2(damageRight, textY), damage, TextSecondary, opacity);
        DrawTextRight(drawList, new Vector2(percentRight, textY), row.DamagePercent, TextSecondary, opacity);
    }

    private bool TryDrawJobIcon(ImDrawListPtr drawList, uint? jobId, Vector2 pos, float size)
    {
        if (jobId is not { } id)
            return false;

        if (classIconsTexture is null || !JobIconCells.TryGetValue(id, out var cell))
            return false;

        if (!classIconsTexture.TryGetWrap(out IDalamudTextureWrap? wrap, out _))
            return false;

        var uv0 = cell / ClassIconGridSize;
        var uv1 = (cell + Vector2.One) / ClassIconGridSize;
        drawList.AddImage(wrap.Handle, pos, pos + new Vector2(size, size), uv0, uv1);
        return true;
    }

    private void UpdateJobCacheFromDalamud()
    {
        try
        {
            var localPlayer = plugin.ObjectTable.LocalPlayer;
            if (localPlayer is not null)
            {
                var localJobId = ClassJobIdFromValue(localPlayer.ClassJob)
                                 ?? ClassJobIdFromValue(plugin.PlayerState.ClassJob);
                var localName = TextFromValue(localPlayer.Name);
                AddJob(localName, localJobId);
                AddJob(playerName, localJobId);
                AddJob("YOU", localJobId);
                AddJob("You", localJobId);
            }

            foreach (var member in plugin.PartyList)
                AddJob(TextFromValue(member.Name), ClassJobIdFromValue(member.ClassJob));
        }
        catch (Exception ex)
        {
            Plugin.Log.Debug(ex, "Failed to update job cache.");
        }
    }

    private void AddJob(string? name, uint? jobId)
    {
        if (string.IsNullOrWhiteSpace(name) || jobId is null or 0)
            return;

        foreach (var alias in NameAliases(name))
            encounterJobCache[alias] = jobId.Value;
    }

    private uint? FindJobId(string? name)
    {
        foreach (var alias in NameAliases(name))
        {
            if (encounterJobCache.TryGetValue(alias, out var jobId))
                return jobId;
        }

        return null;
    }

    private static bool NamesEqual(string? left, string? right)
    {
        foreach (var leftAlias in NameAliases(left))
        {
            foreach (var rightAlias in NameAliases(right))
            {
                if (string.Equals(leftAlias, rightAlias, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }

        return false;
    }

    private static IEnumerable<string> NameAliases(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            yield break;

        var trimmed = name.Trim();
        yield return trimmed;

        var normalized = trimmed.Replace('\u00A0', ' ');
        if (!string.Equals(normalized, trimmed, StringComparison.Ordinal))
            yield return normalized;

        var worldSeparator = normalized.IndexOf('@', StringComparison.Ordinal);
        if (worldSeparator > 0)
            yield return normalized[..worldSeparator].Trim();

        var parentheticalWorld = normalized.IndexOf(" (", StringComparison.Ordinal);
        if (parentheticalWorld > 0 && normalized.EndsWith(')'))
            yield return normalized[..parentheticalWorld].Trim();

        if (string.Equals(normalized, "YOU", StringComparison.OrdinalIgnoreCase))
            yield return "You";
    }

    private string GetContentName(JObject encounter)
    {
        var title = Text(encounter["CurrentZoneName"]) ?? currentZone;
        return IsGenericEncounterName(title) ? "DPS Meter" : title!;
    }

    private string GetTargetName(JObject encounter)
    {
        var title = Text(encounter["title"]) ?? Text(encounter["TITLE"]);
        if (!IsGenericEncounterName(title))
            return title!;

        var target = TextFromValue(plugin.TargetManager.Target?.Name);
        return IsGenericEncounterName(target) ? "Current pull" : target!;
    }

    private static bool IsGenericEncounterName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return true;

        var trimmed = name.Trim();
        return string.Equals(trimmed, "Encounter", StringComparison.OrdinalIgnoreCase)
               || string.Equals(trimmed, "All", StringComparison.OrdinalIgnoreCase)
               || string.Equals(trimmed, "Unknown", StringComparison.OrdinalIgnoreCase);
    }

    private static uint? ClassJobIdFromValue(object? value)
    {
        if (value is null)
            return null;

        try
        {
            return NumberFromObject(value) ?? RowIdFromValue(value);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static uint? RowIdFromValue(object value)
    {
        var valueType = value.GetType();
        foreach (var memberName in new[] { "RowId", "Id", "ClassJobId", "ClassJob" })
        {
            var property = valueType.GetProperty(memberName);
            if (property?.GetValue(value) is { } propertyValue
                && NumberFromObject(propertyValue) is { } propertyNumber and > 0)
                return propertyNumber;

            var field = valueType.GetField(memberName);
            if (field?.GetValue(value) is { } fieldValue
                && NumberFromObject(fieldValue) is { } fieldNumber and > 0)
                return fieldNumber;
        }

        return null;
    }

    private static uint? NumberFromObject(object value)
    {
        try
        {
            return value switch
            {
                byte byteValue => byteValue,
                sbyte sbyteValue when sbyteValue > 0 => (uint)sbyteValue,
                ushort ushortValue => ushortValue,
                short shortValue when shortValue > 0 => (uint)shortValue,
                uint uintValue => uintValue,
                int intValue when intValue > 0 => (uint)intValue,
                ulong ulongValue when ulongValue <= uint.MaxValue => (uint)ulongValue,
                long longValue when longValue is > 0 and <= uint.MaxValue => (uint)longValue,
                Enum enumValue => Convert.ToUInt32(enumValue, CultureInfo.InvariantCulture),
                _ => null,
            };
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static string? TextFromValue(object? value)
    {
        if (value is null)
            return null;

        if (value is string text)
            return text;

        var textValueProperty = value.GetType().GetProperty("TextValue");
        if (textValueProperty?.GetValue(value) is string textValue)
            return textValue;

        return value.ToString();
    }

    private static string? Text(JToken? token)
    {
        var text = token?.ToString();
        return string.IsNullOrWhiteSpace(text) || text == "---" ? null : text;
    }

    private static JObject? AsObject(JToken? token)
    {
        if (token is JObject obj)
            return obj;

        var text = Text(token);
        if (text is null)
            return null;

        try
        {
            return JObject.Parse(text);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static string DescribeKeys(JObject data)
    {
        var keys = data.Properties().Select(property => property.Name).Take(8).ToList();
        return keys.Count == 0 ? "none" : string.Join(", ", keys);
    }

    private static double? Number(JToken? token)
    {
        var text = Text(token);
        if (text is null)
            return null;

        text = text.Replace(",", string.Empty, StringComparison.Ordinal)
                   .Replace("%", string.Empty, StringComparison.Ordinal)
                   .Trim();

        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            ? value
            : null;
    }

    private static TimeSpan ParseDuration(string? duration)
    {
        if (string.IsNullOrWhiteSpace(duration))
            return TimeSpan.Zero;

        var parts = duration.Split(':');
        if (parts.Length == 2
            && int.TryParse(parts[0], out var minutes)
            && int.TryParse(parts[1], out var seconds))
            return new TimeSpan(0, minutes, seconds);

        if (parts.Length == 3
            && int.TryParse(parts[0], out var hours)
            && int.TryParse(parts[1], out minutes)
            && int.TryParse(parts[2], out seconds))
            return new TimeSpan(hours, minutes, seconds);

        return TimeSpan.Zero;
    }

    private static void DrawText(ImDrawListPtr drawList, Vector2 pos, string text, Vector4 color, float opacity)
    {
        _ = opacity;
        drawList.AddText(pos + new Vector2(1, 1), Color(new Vector4(0, 0, 0, 0.72f)), text);
        drawList.AddText(pos, Color(color), text);
    }

    private static void DrawTextRight(ImDrawListPtr drawList, Vector2 pos, string text, Vector4 color, float opacity)
    {
        var size = ImGui.CalcTextSize(text);
        DrawText(drawList, new Vector2(pos.X - size.X, pos.Y), text, color, opacity);
    }

    private static string ShortenText(string text, float maxWidth)
    {
        if (ImGui.CalcTextSize(text).X <= maxWidth)
            return text;

        const string ellipsis = "...";
        var trimmed = text;
        while (trimmed.Length > 0 && ImGui.CalcTextSize(trimmed + ellipsis).X > maxWidth)
            trimmed = trimmed[..^1];

        return trimmed.Length == 0 ? ellipsis : trimmed + ellipsis;
    }

    private static string FormatNumber(double value)
    {
        return value.ToString("N0", CultureInfo.CurrentCulture);
    }

    private static string FormatNumber(long value)
    {
        return value.ToString("N0", CultureInfo.CurrentCulture);
    }

    private static string FormatDuration(TimeSpan duration)
    {
        return duration.TotalHours >= 1
            ? duration.ToString(@"h\:mm\:ss", CultureInfo.CurrentCulture)
            : duration.ToString(@"m\:ss", CultureInfo.CurrentCulture);
    }

    private static uint Color(Vector4 color)
    {
        return ImGui.ColorConvertFloat4ToU32(color);
    }

    private static Vector4 WithOpacity(Vector4 color, float opacity)
    {
        return new Vector4(color.X, color.Y, color.Z, color.W * opacity);
    }

    private static Vector4 Lerp(Vector4 from, Vector4 to, float amount)
    {
        return from + (to - from) * amount;
    }

    private static Vector4 Rgb(int red, int green, int blue)
    {
        return new Vector4(red / 255f, green / 255f, blue / 255f, 0.92f);
    }

    private sealed record DpsSnapshot(
        string ContentName,
        string TargetName,
        bool IsActive,
        TimeSpan Duration,
        double EncounterDps,
        IReadOnlyList<DpsRow> Rows);

    private sealed record DpsRow(
        string Name,
        long Damage,
        double EncounterDps,
        string DamagePercent,
        int Deaths,
        uint? JobId,
        bool IsPlayer);
}
