using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;
using MegaCrit.Sts2.Core.Runs;

namespace MapPathList;

[ModInitializer("Initialize")]
public static class Plugin
{
    public static void Initialize()
    {
        try
        {
            new Harmony("MapPathList").PatchAll(typeof(Plugin).Assembly);
            GD.Print("[MapPathList] Initialized.");
        }
        catch (Exception e)
        {
            GD.PrintErr($"[MapPathList] Failed to initialize: {e}");
        }
    }
}

[HarmonyPatch(typeof(NMapScreen), nameof(NMapScreen._Ready))]
internal static class MapScreenReadyPatch
{
    static void Postfix(NMapScreen __instance)
    {
        try { PathListUi.Attach(__instance); }
        catch (Exception e) { GD.PrintErr($"[MapPathList] Attach failed: {e}"); }
    }
}

[HarmonyPatch(typeof(NMapScreen), nameof(NMapScreen.SetMap))]
internal static class MapScreenSetMapPatch
{
    static void Prefix() => PathListUi.Reset();
    static void Postfix() => PathListUi.ApplyHighlightSafe();
}

[HarmonyPatch(typeof(NMapScreen), nameof(NMapScreen.Open))]
internal static class MapScreenOpenPatch
{
    static void Postfix() => PathListUi.ApplyHighlightSafe();
}

// ESC / back button: close the path list first instead of the map
[HarmonyPatch(typeof(NMapScreen), "OnBackButtonPressed")]
internal static class MapScreenBackPatch
{
    static bool Prefix() => !PathListUi.TryCloseByBack();
}

// fallback when the map's back button is disabled (e.g. must pick a node)
[HarmonyPatch(typeof(NMapScreen), nameof(NMapScreen._Input))]
internal static class MapScreenInputPatch
{
    static void Prefix(NMapScreen __instance, InputEvent inputEvent)
    {
        if (inputEvent is InputEventKey { Keycode: Key.Escape, Pressed: false, Echo: false }
            && PathListUi.IsOpen && !PathListUi.BackButtonEnabled(__instance))
        {
            PathListUi.Hide();
            __instance.GetViewport()?.SetInputAsHandled();
        }
    }
}

// mouse wheel over the path list must not scroll the map behind it
[HarmonyPatch(typeof(NMapScreen), "ProcessScrollEvent")]
internal static class MapScreenScrollPatch
{
    static bool Prefix(InputEvent inputEvent)
        => !((inputEvent is InputEventMouseButton || inputEvent is InputEventPanGesture) && PathListUi.MouseOverPanel());
}

[HarmonyPatch(typeof(NMapScreen), nameof(NMapScreen.Close))]
internal static class MapScreenClosePatch
{
    static void Prefix() => PathListUi.Hide();
}

internal sealed class RouteGroup
{
    public string Key;
    public string Sequence;
    public int Elite, Rest, Shop, Unknown, Monster, Treasure;
    public readonly List<List<MapCoord>> Paths = new();
    public int Count => Paths.Count;
}

internal static class PathListUi
{
    private static readonly AccessTools.FieldRef<NMapScreen, ActMap> MapRef =
        AccessTools.FieldRefAccess<NMapScreen, ActMap>("_map");
    private static readonly AccessTools.FieldRef<NMapScreen, RunState> RunStateRef =
        AccessTools.FieldRefAccess<NMapScreen, RunState>("_runState");
    private static readonly AccessTools.FieldRef<NMapScreen, Dictionary<(MapCoord, MapCoord), IReadOnlyList<TextureRect>>> PathsRef =
        AccessTools.FieldRefAccess<NMapScreen, Dictionary<(MapCoord, MapCoord), IReadOnlyList<TextureRect>>>("_paths");

    private const int MaxPaths = 50000;
    private const int MaxRows = 200;
    private static readonly Color HighlightColor = new(0.15f, 0.95f, 1f);

    private static NMapScreen _screen;
    private static Font _font;
    private static Button _toggle;
    private static PanelContainer _panel;
    private static Label _summary;
    private static VBoxContainer _rows;
    private static Button _groupButton;
    private static readonly List<Button> _sortButtons = new();
    private static readonly Dictionary<Button, Label> _sortMarks = new();

    private static List<RouteGroup> _groups = new();
    private static readonly List<(string key, bool desc)> _sortKeys = new() { ("Elite", true) };
    private static bool _groupByCounts;
    private static string _selectedKey;
    private static List<List<MapCoord>> _hlPaths;
    private static int _hlAct = -1;
    private static Label _seqHeader;
    private static HBoxContainer _seqHeaderBox;
    private static Button _fadeButton;
    private static ScrollContainer _scroll;
    private static Label _footer;
    private static bool _faded;
    private static Color _bgColor = new(0.80f, 0.77f, 0.84f, 0.98f);
    private const float FadeBgAlpha = 0.25f, FadeContentAlpha = 0.65f;

    private static readonly AccessTools.FieldRef<NMapScreen, MegaCrit.Sts2.Core.Nodes.CommonUi.NBackButton> BackRef =
        AccessTools.FieldRefAccess<NMapScreen, MegaCrit.Sts2.Core.Nodes.CommonUi.NBackButton>("_backButton");

    public static bool IsOpen => Alive(_panel) && _panel.Visible;

    public static bool MouseOverPanel()
    {
        try { return IsOpen && _panel.GetGlobalRect().HasPoint(_panel.GetGlobalMousePosition()); }
        catch { return false; }
    }

    public static bool BackButtonEnabled(NMapScreen screen)
    {
        try { var b = BackRef(screen); return b != null && b.IsEnabled; }
        catch { return false; }
    }

    public static bool TryCloseByBack()
    {
        if (!IsOpen) return false;
        Hide();
        return true;
    }

    private static HBoxContainer _topRow;
    private static Tween _fadeTween;
    private const double FadeTime = 0.18;

    private static void SetFaded(bool faded, bool instant = false)
    {
        _faded = faded;
        float bgA = faded ? FadeBgAlpha : _bgColor.A;
        float a = faded ? FadeContentAlpha : 1f;
        var targets = new List<Control> { _topRow, _seqHeader, _scroll, _footer };
        targets.AddRange(_sortButtons);
        if (Alive(_fadeButton)) _fadeButton.Text = faded ? "불투명하게" : "반투명하게";

        if (_fadeTween != null && _fadeTween.IsValid()) _fadeTween.Kill();
        if (_bg != null) _bg.BgColor = new Color(_bgColor, _bg.BgColor.A);
        if (instant || !Alive(_panel) || !_panel.Visible)
        {
            if (_bg != null) _bg.BgColor = new Color(_bgColor, bgA);
            foreach (var c in targets) if (Alive(c)) c.Modulate = new Color(1, 1, 1, a);
            return;
        }
        _fadeTween = _panel.CreateTween().SetParallel().SetTrans(Tween.TransitionType.Quad).SetEase(Tween.EaseType.Out);
        if (_bg != null) _fadeTween.TweenProperty(_bg, "bg_color:a", bgA, FadeTime);
        foreach (var c in targets)
            if (Alive(c)) _fadeTween.TweenProperty(c, "modulate:a", a, FadeTime);
    }
    private static readonly Dictionary<TextureRect, (Color, Vector2)> _saved = new();

    private static readonly (string key, string label)[] Columns =
    {
        ("Elite", "엘리트"), ("Rest", "휴식"), ("Shop", "상인"), ("Unknown", "미지"),
        ("Monster", "적"), ("Treasure", "보물"), ("Count", "경로 수"),
    };

    public static void Attach(NMapScreen screen)
    {
        _screen = screen;
        _sortButtons.Clear();
        _sortMarks.Clear();
        _saved.Clear();
        _font = screen.GetNodeOrNull<Control>("MapLegend/Header")?.GetThemeFont("font");

        _toggle = MakeButton("경로 목록", 22);
        _toggle.Position = new Vector2(60, 900);
        _toggle.CustomMinimumSize = new Vector2(190, 56);
        _toggle.Pressed += Toggle;
        screen.AddChild(_toggle);

        _panel = new PanelContainer
        {
            Position = new Vector2(90, 200),
            CustomMinimumSize = new Vector2(1740, 730),
            Size = new Vector2(1740, 730),
            MouseFilter = Control.MouseFilterEnum.Stop,
            Visible = false,
        };
        _bg = new StyleBoxFlat
        {
            BgColor = ParchmentDefault,
            BorderColor = new Color(0.25f, 0.2f, 0.18f),
            ContentMarginLeft = 16, ContentMarginRight = 16, ContentMarginTop = 12, ContentMarginBottom = 12,
            ShadowColor = new Color(0, 0, 0, 0.5f),
            ShadowSize = 12,
        };
        _bg.SetBorderWidthAll(3);
        _bg.SetCornerRadiusAll(6);
        _panel.AddThemeStyleboxOverride("panel", _bg);
        screen.AddChild(_panel);

        var root = new VBoxContainer();
        root.AddThemeConstantOverride("separation", 8);
        _panel.AddChild(root);

        var top = _topRow = new HBoxContainer();
        top.AddThemeConstantOverride("separation", 10);
        root.AddChild(top);
        _summary = MakeLabel("", 20);
        _summary.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        top.AddChild(_summary);
        _groupButton = MakeButton("", 18);
        _groupButton.Pressed += () => { _groupByCounts = !_groupByCounts; Rebuild(); };
        top.AddChild(_groupButton);
        var resetSort = MakeButton("정렬 초기화", 18);
        resetSort.Pressed += () => { _sortKeys.Clear(); Rebuild(); };
        top.AddChild(resetSort);
        var clearHl = MakeButton("지도 표시 해제", 18);
        clearHl.Pressed += () => { _hlPaths = null; _selectedKey = null; ClearHighlight(); Rebuild(); };
        top.AddChild(clearHl);
        var close = MakeButton("닫기", 18);
        close.Pressed += Hide;
        top.AddChild(close);

        var header = new HBoxContainer();
        header.AddThemeConstantOverride("separation", 4);
        root.AddChild(header);
        _seqHeaderBox = new HBoxContainer();
        _seqHeaderBox.AddThemeConstantOverride("separation", 8);
        header.AddChild(_seqHeaderBox);
        _seqHeader = MakeLabel("경로 (왼쪽 = 다음 칸 → 오른쪽 = 보스 직전)", 18);
        _seqHeader.ClipText = true;
        _seqHeader.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        _seqHeaderBox.AddChild(_seqHeader);
        _fadeButton = MakeButton("반투명하게", 18);
        _fadeButton.CustomMinimumSize = new Vector2(130, 44);
        _fadeButton.Pressed += () => SetFaded(!_faded);
        _seqHeaderBox.AddChild(_fadeButton);
        foreach (var (key, label) in Columns)
        {
            var b = MakeButton(label, 16);
            b.CustomMinimumSize = new Vector2(key == "Count" ? ColCountW : ColW, 44);
            var icon = IconFor(key);
            if (icon != null)
            {
                b.Icon = icon;
                b.ExpandIcon = true;
                b.IconAlignment = HorizontalAlignment.Center;
                b.AddThemeConstantOverride("icon_max_width", 30);
                b.TooltipText = label;
            }
            b.SetMeta("sortKey", key);
            var mark = MakeLabel("", 14);
            mark.MouseFilter = Control.MouseFilterEnum.Ignore;
            mark.HorizontalAlignment = HorizontalAlignment.Right;
            mark.VerticalAlignment = VerticalAlignment.Top;
            mark.SetAnchorsPreset(Control.LayoutPreset.FullRect);
            mark.OffsetRight = -3;
            mark.OffsetTop = -1;
            mark.AddThemeColorOverride("font_color", new Color(1f, 0.85f, 0.3f));
            mark.AddThemeColorOverride("font_outline_color", Colors.Black);
            mark.AddThemeConstantOverride("outline_size", 4);
            b.AddChild(mark);
            _sortMarks[b] = mark;
            b.Pressed += () => OnSort(key);
            header.AddChild(b);
            _sortButtons.Add(b);
        }

        var scroll = _scroll = new ScrollContainer
        {
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Auto,
        };
        root.AddChild(scroll);
        _rows = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        _rows.AddThemeConstantOverride("separation", 2);
        scroll.AddChild(_rows);

        root.AddChild(_footer = MakeLabel("행을 클릭하면 지도에 하늘색으로 경로가 계속 표시됩니다 (창을 닫거나 전투 후에도 유지). 다시 클릭하거나 '지도 표시 해제'로 끔.  열 아이콘 클릭: 많은순(▼) 켜기/끄기. 여러 개 누르면 누른 순서대로 우선순위(숫자).  ESC로 닫기.", 16));
    }

    // ---------- textures ----------

    private static readonly Color ParchmentDefault = new(0.80f, 0.77f, 0.84f);
    private static readonly Color InkColor = new(0.17f, 0.13f, 0.13f);
    private static StyleBoxFlat _bg;
    private static Color _dotColor = new(0.3f, 0.27f, 0.3f);
    private static PackedScene _dotScene;
    private static readonly Dictionary<MapPointType, Texture2D> _icons = new();

    private const int ColW = 60, ColCountW = 84;
    private const int IconSize = 36, Spacing = 74, RowH = 46, IndexW = 44;

    private static Texture2D Icon(MapPointType t)
    {
        if (_icons.TryGetValue(t, out var tex)) return tex;
        try
        {
            tex = ResourceLoader.Load<Texture2D>(NNormalMapPoint.IconPath(NNormalMapPoint.IconName(t)), null, ResourceLoader.CacheMode.Reuse);
        }
        catch { tex = null; }
        _icons[t] = tex;
        return tex;
    }

    private static Texture2D IconFor(string key) => key switch
    {
        "Elite" => Icon(MapPointType.Elite),
        "Rest" => Icon(MapPointType.RestSite),
        "Shop" => Icon(MapPointType.Shop),
        "Unknown" => Icon(MapPointType.Unknown),
        "Monster" => Icon(MapPointType.Monster),
        "Treasure" => Icon(MapPointType.Treasure),
        _ => null,
    };

    private static MapPointType TypeOf(char c) => c switch
    {
        'M' => MapPointType.Monster,
        'E' => MapPointType.Elite,
        'R' => MapPointType.RestSite,
        'S' => MapPointType.Shop,
        'U' => MapPointType.Unknown,
        'T' => MapPointType.Treasure,
        'A' => MapPointType.Ancient,
        _ => MapPointType.Unassigned,
    };

    private static void ApplyActColors()
    {
        try
        {
            var act = RunStateRef(_screen)?.Act;
            if (act != null)
            {
                var c = act.MapBgColor;
                _bgColor = new Color(c.R, c.G, c.B, 0.98f);
                _dotColor = act.MapUntraveledColor;
            }
        }
        catch (Exception e) { GD.PrintErr($"[MapPathList] act colors: {e.Message}"); }
    }

    private static TextureRect MakeDot()
    {
        try
        {
            _dotScene ??= ResourceLoader.Load<PackedScene>("res://scenes/ui/map_dot.tscn");
            var d = _dotScene?.Instantiate<TextureRect>();
            if (d != null) return d;
        }
        catch { }
        return null;
    }

    private static bool Alive(GodotObject o) => o != null && GodotObject.IsInstanceValid(o);

    private static void Toggle()
    {
        if (!Alive(_panel)) return;
        if (_panel.Visible) { Hide(); return; }
        ApplyActColors();
        SetFaded(_faded, true);
        Compute();
        Rebuild();
        _panel.Visible = true;
    }

    public static void Hide()
    {
        if (Alive(_panel)) _panel.Visible = false;
    }

    public static void Reset()
    {
        _saved.Clear(); // dots are about to be recreated
        if (Alive(_panel)) _panel.Visible = false;
    }

    // click: add (most first) -> remove
    private static void OnSort(string key)
    {
        int i = _sortKeys.FindIndex(s => s.key == key);
        if (i < 0) _sortKeys.Add((key, true));
        else _sortKeys.RemoveAt(i);
        Rebuild();
    }

    // ---------- path enumeration ----------

    private static void Compute()
    {
        _groups = new List<RouteGroup>();
        var map = MapRef(_screen);
        var run = RunStateRef(_screen);
        if (map == null || run == null) return;

        MapPoint start;
        var visited = run.VisitedMapCoords;
        if (visited != null && visited.Count > 0)
            start = map.GetPoint(visited[visited.Count - 1]) ?? map.StartingMapPoint;
        else
            start = map.StartingMapPoint;
        if (start == null) return;

        var all = new List<List<MapPoint>>();
        var stack = new List<MapPoint> { start };
        bool truncated = false;
        Dfs(start, stack, all, ref truncated);

        var dict = new Dictionary<string, RouteGroup>();
        foreach (var path in all)
        {
            var nodes = path.Skip(1).Where(p => p.PointType != MapPointType.Boss).ToList();
            var seq = new StringBuilder();
            var g = new RouteGroup();
            foreach (var p in nodes)
            {
                seq.Append(Code(p.PointType));
                switch (p.PointType)
                {
                    case MapPointType.Elite: g.Elite++; break;
                    case MapPointType.RestSite: g.Rest++; break;
                    case MapPointType.Shop: g.Shop++; break;
                    case MapPointType.Unknown: g.Unknown++; break;
                    case MapPointType.Monster: g.Monster++; break;
                    case MapPointType.Treasure: g.Treasure++; break;
                }
            }
            g.Sequence = seq.ToString();
            string key = _groupByCounts
                ? $"{g.Elite}/{g.Rest}/{g.Shop}/{g.Unknown}/{g.Monster}/{g.Treasure}"
                : g.Sequence;
            if (!dict.TryGetValue(key, out var existing))
            {
                g.Key = key;
                dict[key] = existing = g;
            }
            existing.Paths.Add(path.Select(p => p.coord).ToList());
        }
        _groups = dict.Values.ToList();
        _truncated = truncated;
        _totalPaths = all.Count;
    }

    private static bool _truncated;
    private static int _totalPaths;

    private static void Dfs(MapPoint node, List<MapPoint> stack, List<List<MapPoint>> result, ref bool truncated)
    {
        if (result.Count >= MaxPaths) { truncated = true; return; }
        if (node.PointType == MapPointType.Boss || node.Children.Count == 0)
        {
            if (stack.Count > 1) result.Add(new List<MapPoint>(stack));
            return;
        }
        foreach (var child in node.Children.OrderBy(c => c.coord.col))
        {
            stack.Add(child);
            Dfs(child, stack, result, ref truncated);
            stack.RemoveAt(stack.Count - 1);
        }
    }

    private static char Code(MapPointType t) => t switch
    {
        MapPointType.Monster => 'M',
        MapPointType.Elite => 'E',
        MapPointType.RestSite => 'R',
        MapPointType.Shop => 'S',
        MapPointType.Unknown => 'U',
        MapPointType.Treasure => 'T',
        MapPointType.Ancient => 'A',
        _ => '-',
    };

    private static int Value(RouteGroup g, string key) => key switch
    {
        "Elite" => g.Elite, "Rest" => g.Rest, "Shop" => g.Shop, "Unknown" => g.Unknown,
        "Monster" => g.Monster, "Treasure" => g.Treasure, _ => g.Count,
    };

    // ---------- UI ----------

    private static int _maxLen;

    private static void Rebuild()
    {
        if (!Alive(_rows)) return;
        // regroup if grouping mode changed since compute
        bool needRegroup = _groups.Count > 0 && _groups[0].Key.Contains('/') != _groupByCounts;
        if (needRegroup) Compute();

        foreach (var c in _rows.GetChildren()) c.QueueFree();

        _groupButton.Text = _groupByCounts ? "묶기: 개수 같으면" : "묶기: 순서 같으면";
        foreach (var b in _sortButtons)
        {
            string key = (string)b.GetMeta("sortKey");
            string label = IconFor(key) != null ? "" : Columns.First(c => c.key == key).label;
            int pri = _sortKeys.FindIndex(s => s.key == key);
            bool on = pri >= 0;
            string mark = on ? (_sortKeys.Count > 1 ? $"{pri + 1}" : "") + "▼" : "";
            b.Text = label;
            if (_sortMarks.TryGetValue(b, out var ml) && Alive(ml)) ml.Text = mark;
            var sel = new StyleBoxFlat { BgColor = new Color(0.15f, 0.55f, 0.65f, 0.9f) };
            sel.SetCornerRadiusAll(4);
            if (on) { b.AddThemeStyleboxOverride("normal", sel); }
            else b.RemoveThemeStyleboxOverride("normal");
        }

        IOrderedEnumerable<RouteGroup> sorted = _groups.OrderBy(_ => 0);
        foreach (var (key, desc) in _sortKeys)
        {
            var k = key;
            sorted = desc ? sorted.ThenByDescending(g => Value(g, k)) : sorted.ThenBy(g => Value(g, k));
        }
        var list = sorted.ThenByDescending(g => g.Count).ThenBy(g => g.Sequence).ToList();
        _maxLen = _groups.Count == 0 ? 0 : _groups.Max(g => g.Sequence.Length);
        _seqHeaderBox.CustomMinimumSize = new Vector2(IndexW + 4 + TrackWidth(), 0);

        string trunc = _truncated ? $" (최대 {MaxPaths}개까지만 계산)" : "";
        _summary.Text = _groups.Count == 0
            ? "갈 수 있는 경로가 없습니다."
            : $"보스까지 총 {_totalPaths}개 경로 · 서로 다른 구성 {_groups.Count}개{trunc}";

        int i = 0;
        foreach (var g in list)
        {
            if (i >= MaxRows)
            {
                _rows.AddChild(MakeLabel($"... 외 {list.Count - MaxRows}개 (정렬로 상위만 표시)", 16));
                break;
            }
            _rows.AddChild(MakeRow(++i, g));
        }
    }

    private static Control MakeRow(int index, RouteGroup g)
    {
        var btn = new Button
        {
            ToggleMode = false,
            CustomMinimumSize = new Vector2(0, RowH),
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            FocusMode = Control.FocusModeEnum.None,
        };
        var normal = new StyleBoxFlat
        {
            BgColor = g.Key == _selectedKey ? new Color(0.15f, 0.75f, 0.85f, 0.35f)
                : new Color(0, 0, 0, index % 2 == 0 ? 0.07f : 0.0f),
        };
        normal.SetCornerRadiusAll(4);
        var hover = new StyleBoxFlat { BgColor = new Color(1, 1, 1, 0.25f) };
        hover.SetCornerRadiusAll(4);
        btn.AddThemeStyleboxOverride("normal", normal);
        btn.AddThemeStyleboxOverride("hover", hover);
        btn.AddThemeStyleboxOverride("pressed", hover);
        btn.Pressed += () => Select(g);

        var hb = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        hb.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        hb.AddThemeConstantOverride("separation", 4);
        btn.AddChild(hb);

        // index number
        var idx = MakeLabel($"{index}.", 18);
        idx.CustomMinimumSize = new Vector2(IndexW, 0);
        idx.HorizontalAlignment = HorizontalAlignment.Right;
        idx.Modulate = new Color(1, 1, 1, 0.6f);
        idx.MouseFilter = Control.MouseFilterEnum.Ignore;
        hb.AddChild(idx);

        // map-like track: icons joined by dotted lines
        var track = new Control
        {
            CustomMinimumSize = new Vector2(TrackWidth(), RowH),
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        hb.AddChild(track);
        float y = RowH / 2f;
        float x0 = 14 + IconSize / 2f;
        for (int k = 0; k < g.Sequence.Length; k++)
        {
            float cx = x0 + k * Spacing;
            if (k > 0) AddDots(track, cx - Spacing + IconSize / 2f, cx - IconSize / 2f, y);
            var tex = Icon(TypeOf(g.Sequence[k]));
            var icon = new TextureRect
            {
                Texture = tex,
                ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
                Size = new Vector2(IconSize, IconSize),
                Position = new Vector2(cx - IconSize / 2f, y - IconSize / 2f),
                MouseFilter = Control.MouseFilterEnum.Ignore,
            };
            track.AddChild(icon);
            if (tex == null)
            {
                var fallback = MakeLabel(g.Sequence[k].ToString(), 20);
                fallback.Position = icon.Position;
                track.AddChild(fallback);
            }
        }
        if (_groupByCounts && g.Count > 1)
        {
            var rep = MakeLabel("(대표 경로)", 15);
            rep.Modulate = new Color(1, 1, 1, 0.6f);
            rep.Position = new Vector2(x0 + g.Sequence.Length * Spacing - Spacing / 2f, y - 12);
            track.AddChild(rep);
        }

        foreach (var (key, _) in Columns)
        {
            int v = Value(g, key);
            var l = MakeLabel(key == "Count" ? $"×{v}" : v.ToString(), 20);
            l.CustomMinimumSize = new Vector2(key == "Count" ? ColCountW : ColW, 0);
            l.HorizontalAlignment = HorizontalAlignment.Center;
            l.MouseFilter = Control.MouseFilterEnum.Ignore;
            if (v == 0 && key != "Count") l.Modulate = new Color(1, 1, 1, 0.3f);
            hb.AddChild(l);
        }
        hb.AddChild(new Control { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, MouseFilter = Control.MouseFilterEnum.Ignore });
        return btn;
    }

    private static int TrackWidth() => Math.Max(1, _maxLen) * Spacing + 8;

    private static Texture2D _dotTex;
    private static bool _dotTried;

    private static Texture2D DotTexture()
    {
        if (_dotTried) return _dotTex;
        _dotTried = true;
        var d = MakeDot();
        if (d != null) { _dotTex = d.Texture; d.Free(); }
        return _dotTex;
    }

    private static void AddDots(Control parent, float xStart, float xEnd, float y)
    {
        const float pitch = 13f;
        float len = xEnd - xStart;
        int n = Math.Max(1, (int)(len / pitch) - 1);
        float step = len / (n + 1);
        var tex = DotTexture();
        var color = new Color(InkColor, 0.75f);
        for (int i = 1; i <= n; i++)
        {
            float cx = xStart + step * i;
            Control dot;
            if (tex != null)
            {
                var tr = new TextureRect
                {
                    Texture = tex,
                    ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                    StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
                    Size = new Vector2(12, 12),
                    PivotOffset = new Vector2(6, 6),
                    Rotation = Mathf.Pi / 2f,
                };
                dot = tr;
            }
            else
            {
                dot = new ColorRect { Color = Colors.White, Size = new Vector2(7, 3), PivotOffset = new Vector2(3.5f, 1.5f) };
            }
            dot.MouseFilter = Control.MouseFilterEnum.Ignore;
            dot.Modulate = color;
            dot.Position = new Vector2(cx, y) - dot.Size * 0.5f;
            parent.AddChild(dot);
        }
    }

    private static void Select(RouteGroup g)
    {
        if (_selectedKey == g.Key)
        {
            _selectedKey = null;
            _hlPaths = null;
        }
        else
        {
            _selectedKey = g.Key;
            _hlPaths = g.Paths.Select(p => new List<MapCoord>(p)).ToList();
            _hlAct = RunStateRef(_screen)?.CurrentActIndex ?? -1;
        }
        ApplyHighlight();
        Rebuild();
    }

    public static void ApplyHighlightSafe()
    {
        try { ApplyHighlight(); }
        catch (Exception e) { GD.PrintErr($"[MapPathList] highlight: {e.Message}"); }
    }

    private static void ApplyHighlight()
    {
        ClearHighlight();
        if (_hlPaths == null || !Alive(_screen)) return;
        var run = RunStateRef(_screen);
        var paths = PathsRef(_screen);
        if (run == null || paths == null) return;
        if (run.CurrentActIndex != _hlAct) { _hlPaths = null; _selectedKey = null; return; }

        var visited = run.VisitedMapCoords;
        var visitedSet = new HashSet<MapCoord>(visited);
        // keep highlighting the chosen route even after taking a different path
        foreach (var coords in _hlPaths)
        {
            for (int i = 0; i + 1 < coords.Count; i++)
            {
                if (visitedSet.Contains(coords[i]) && visitedSet.Contains(coords[i + 1])) continue; // already walked
                if (!paths.TryGetValue((coords[i], coords[i + 1]), out var dots)) continue;
                foreach (var d in dots)
                {
                    if (!Alive(d)) continue;
                    if (!_saved.ContainsKey(d)) _saved[d] = (d.Modulate, d.Scale);
                    d.Modulate = HighlightColor;
                    d.Scale = Vector2.One * 1.5f;
                }
            }
        }
    }

    private static void ClearHighlight()
    {
        foreach (var (d, (mod, scale)) in _saved)
        {
            if (!Alive(d)) continue;
            if (d.Modulate != HighlightColor) continue; // game recoloured it (e.g. traveled)
            d.Modulate = mod;
            d.Scale = scale;
        }
        _saved.Clear();
    }

    private static Button MakeButton(string text, int size)
    {
        var b = new Button { Text = text, FocusMode = Control.FocusModeEnum.None };
        if (_font != null) b.AddThemeFontOverride("font", _font);
        b.AddThemeFontSizeOverride("font_size", size);
        return b;
    }

    private static Label MakeLabel(string text, int size)
    {
        var l = new Label { Text = text, VerticalAlignment = VerticalAlignment.Center };
        l.AddThemeColorOverride("font_color", InkColor);
        if (_font != null) l.AddThemeFontOverride("font", _font);
        l.AddThemeFontSizeOverride("font_size", size);
        return l;
    }
}
