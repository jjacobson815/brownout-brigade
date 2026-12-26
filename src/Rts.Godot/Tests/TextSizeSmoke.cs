using Godot;
using Rts.Core.Math;
using Rts.Core.Simulation;
using System.Reflection;

namespace Rts.GodotApp;

/// <summary>Actual menu, reference pages, result and match controls at both text sizes and screen sizes.</summary>
public partial class TextSizeSmoke : Node
{
    private static readonly BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private static readonly Key[] TabKeys = [Key.F1, Key.F2, Key.F3, Key.F4, Key.F5];
    private static readonly string[] TabNames = ["Buildings", "Defenses", "Infantry", "Vehicles", "Aircraft"];
    private static void Check(bool condition, string label)
    {
        if (!condition) throw new InvalidOperationException(label);
        GD.Print("PASS " + label);
    }
    public override void _Ready() => CallDeferred(nameof(Run));
    private async Task Frames(int n = 3)
    {
        for (int i = 0; i < n; i++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    }
    private static IEnumerable<Node> Descendants(Node n)
    {
        yield return n;
        foreach (Node child in n.GetChildren())
            foreach (var entry in Descendants(child)) yield return entry;
    }
    private static IEnumerable<ScrollContainer> ScrollParents(Control control)
    {
        for (Node? p = control.GetParent(); p is not null; p = p.GetParent())
            if (p is ScrollContainer s) yield return s;
    }
    private async Task Reveal(Control control)
    {
        foreach (var scroll in ScrollParents(control)) scroll.EnsureControlVisible(control);
        if (control.FocusMode != Control.FocusModeEnum.None) control.GrabFocus();
        await Frames(4);
    }
    private async Task Click(Button button)
    {
        await Reveal(button);
        Vector2 p = button.GetGlobalRect().GetCenter();
        Check(GetViewport().GetVisibleRect().HasPoint(p), $"{button.Name} reachable on screen");
        GetViewport().PushInput(new InputEventMouseMotion { Position = p, GlobalPosition = p }, true);
        await Frames(2);
        GetViewport().PushInput(new InputEventMouseButton { Position = p, GlobalPosition = p, ButtonIndex = MouseButton.Left, Pressed = true }, true);
        await Frames(2);
        GetViewport().PushInput(new InputEventMouseButton { Position = p, GlobalPosition = p, ButtonIndex = MouseButton.Left, Pressed = false }, true);
        await Frames(3);
    }
    private async Task KeyPress(Key key)
    {
        GetViewport().PushInput(new InputEventKey { Pressed = true, Keycode = key }, true);
        await Frames(2);
        GetViewport().PushInput(new InputEventKey { Pressed = false, Keycode = key }, true);
        await Frames(2);
    }
    private async Task Capture(string tag, Vector2I size, UiTextSize textSize, string env = "BB_D29_SCREENSHOTS")
    {
        string? folder = System.Environment.GetEnvironmentVariable(env);
        if (DisplayServer.GetName() == "headless" || string.IsNullOrWhiteSpace(folder)) return;
        folder = Path.Combine(folder, $"{textSize.ToString().ToLowerInvariant()}-{size.X}x{size.Y}");
        Directory.CreateDirectory(folder);
        // Keep real 3D for screenshots; the intervening input/layout checks only need UI.
        bool disabled = GetViewport().Disable3D;
        try
        {
            if (disabled)
            {
                GetViewport().Disable3D = false;
                await Frames(3);
            }
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            using var image = GetViewport().GetTexture().GetImage();
            Check(image.GetWidth() == size.X && image.GetHeight() == size.Y, $"actual {textSize} {tag} {size}");
            Check(image.SavePng(Path.Combine(folder, tag + ".png")) == Error.Ok, "screenshot saved: " + tag);
        }
        finally { GetViewport().Disable3D = disabled; }
    }
    private static Button FindButton(Node root, string name) =>
        root.FindChild(name, true, false) as Button ?? throw new InvalidOperationException("missing " + name);

    // Measure text inside its actual control, not the off-screen portion of an intentionally scrollable list.
    private void Fit(Node root, string phase)
    {
        int count = 0;
        var viewport = GetViewport().GetVisibleRect();
        foreach (Control c in Descendants(root).OfType<Control>().Where(x => x.IsVisibleInTree()))
        {
            string? text = c switch { Label l => l.Text, Button b => b.Text, _ => null };
            if (!string.IsNullOrWhiteSpace(text))
            {
                count++;
                var min = c.GetCombinedMinimumSize();
                Check(c.Size.X + 1 >= min.X && c.Size.Y + 1 >= min.Y,
                    $"{phase} {c.Name} fits measured minimum {c.Size}/{min}");
                if (c is Label label)
                {
                    Check(label.GetVisibleLineCount() >= label.GetLineCount(),
                        $"{phase} {c.Name} all text lines visible ({label.GetVisibleLineCount()}/{label.GetLineCount()})");
                }
                if (!ScrollParents(c).Any())
                    Check(viewport.Encloses(c.GetGlobalRect().Grow(-.5f)), $"{phase} {c.Name} within viewport");
            }
            if (c is ItemList list)
            {
                using var font = list.GetThemeFont("font");
                int fontSize = list.GetThemeFontSize("font_size");
                for (int i = 0; i < list.ItemCount; i++)
                {
                    string item = list.GetItemText(i);
                    float width = font.GetStringSize(item, HorizontalAlignment.Left, -1, fontSize).X;
                    Check(width <= list.Size.X - 16, $"{phase} list item fits: {item}");
                }
            }
        }
        int overlaps = 0;
        foreach (var parent in Descendants(root))
        {
            var siblings = parent.GetChildren().OfType<Control>().Where(c => c.IsVisibleInTree() &&
                (c is Label l && !string.IsNullOrWhiteSpace(l.Text) || c is Button b && !string.IsNullOrWhiteSpace(b.Text))).ToArray();
            for (int i = 0; i < siblings.Length; i++)
                for (int j = i + 1; j < siblings.Length; j++)
                    if (siblings[i].GetGlobalRect().Grow(-.5f).Intersects(siblings[j].GetGlobalRect().Grow(-.5f))) overlaps++;
        }
        Check(overlaps == 0, phase + " no overlapping sibling text controls");
        Check(count > 0, phase + " checked actual visible text");
    }

    private async Task SetSize(SettingsPage page, UiTextSize size)
    {
        var option = (OptionButton)page.FindChild("TextSize", true, false)!;
        Check(option is not null && option.ItemCount == 2, "actual normal/large option present");
        option!.Select((int)size);
        option.EmitSignal(OptionButton.SignalName.ItemSelected, (long)size);
        await Frames(5);
        Check(TextSizePreferences.Current == size && TextSizePreferences.Load() == size, "size remembered in config");
        using var cfg = new ConfigFile();
        Check(cfg.Load("user://settings.cfg") == Error.Ok && cfg.GetValue("d29-smoke", "sentinel", "").AsString() == "preserve",
            "text size preserves unrelated settings");
    }

    private async Task StartPages(Vector2I size, UiTextSize mode)
    {
        TextSizePreferences.Save(UiTextSize.Normal);
        SkirmishLaunch.Select(new SkirmishChoice("proving_ground", "normal", 2026));
        var start = GD.Load<PackedScene>(SkirmishLaunch.MenuScene).Instantiate<StartScreen>();
        GetTree().Root.AddChild(start);
        await Frames(5);
        await Click(FindButton(start, "Settings"));
        var settings = (SettingsPage)start.FindChild("SettingsPage", true, false)!;
        Check(settings.Visible, "start settings page open");
        var normal = ((OptionButton)settings.FindChild("TextSize", true, false)!).GetThemeFontSize("font_size");
        var nativeTooltip = (Control)settings.FindChild("SoundVolume", true, false)!;
        int normalTooltip = nativeTooltip.GetThemeFontSize("font_size", "TooltipLabel");
        await SetSize(settings, UiTextSize.Large);
        int large = ((OptionButton)settings.FindChild("TextSize", true, false)!).GetThemeFontSize("font_size");
        Check(large == (normal * 5 + 2) / 4, "live large text is 125% (rounded)");
        Check(nativeTooltip.GetThemeFontSize("font_size", "TooltipLabel") == (normalTooltip * 5 + 2) / 4,
            "native tooltip font also scales 125%");
        await SetSize(settings, UiTextSize.Normal);
        Check(((OptionButton)settings.FindChild("TextSize", true, false)!).GetThemeFontSize("font_size") == normal,
            "return to normal does not compound scaling");
        await SetSize(settings, mode);
        Fit(settings, "start settings");
        await Capture("settings", size, mode);
        await Click(FindButton(settings, "SettingsBack"));
        Fit(start, "start menu");
        await Capture("start", size, mode);

        var maps = (ItemList)start.FindChild("MapList", true, false)!;
        var missions = (ItemList)start.FindChild("MissionList", true, false)!;
        var startMatch = FindButton(start, "StartMatch");
        var startMission = FindButton(start, "StartMission");
        var description = (Label)start.FindChild("Description", true, false)!;
        Check(maps.GetSelectedItems().Length == 1 && missions.GetSelectedItems().Length == 0 &&
            !startMatch.Disabled && startMission.Disabled, "BB-D34 only the default skirmish is selected");
        foreach (int missionIndex in new[] { 1, 4 })
        {
            missions.Select(missionIndex);
            missions.EmitSignal(ItemList.SignalName.ItemSelected, (long)missionIndex);
            await Frames();
            Check(maps.GetSelectedItems().Length == 0 && missions.GetSelectedItems().SequenceEqual(new[] { missionIndex })
                  && startMatch.Disabled && !startMission.Disabled, "BB-D34 mission alone is selected and launchable");
            Check(description.Text.Contains("3 minutes") && !description.Text.Contains("ticks", StringComparison.OrdinalIgnoreCase),
                "BB-D34 mission duration is player-facing minutes, not ticks");
        }
        await Capture("mission-selection", size, mode, "BB_D34_SCREENSHOTS");
        maps.Select(0);
        maps.EmitSignal(ItemList.SignalName.ItemSelected, 0L);
        await Frames();
        Check(maps.GetSelectedItems().SequenceEqual(new[] { 0 }) && missions.GetSelectedItems().Length == 0
            && !startMatch.Disabled && startMission.Disabled, "BB-D34 map selection restores only skirmish");

        await Click(FindButton(start, "Controls"));
        var controls = (ControlsPage)start.FindChild("ControlsPage", true, false)!;
        Check(controls.Visible, "controls page open");
        Fit(controls, "controls");
        var scroll = (ScrollContainer)controls.FindChild("ControlsScroll", true, false)!;
        scroll.ScrollVertical = 100000;
        await Frames();
        Check(scroll.ScrollVertical > 0, "controls lower rows reachable by scrolling");
        scroll.ScrollVertical = 0;
        await Frames();
        await Capture("controls", size, mode);
        await Click(FindButton(controls, "ControlsBack"));

        await Click(FindButton(start, "FieldGuide"));
        var guide = (FieldGuidePage)start.FindChild("FieldGuidePage", true, false)!;
        Check(guide.Visible, "field guide page open");
        var list = (ItemList)guide.FindChild("FieldGuideList", true, false)!;
        string[] orderedGuide = ["Construction Yard", "Power Plant", "Ore Refinery", "Barracks", "War Factory", "Airfield",
            "Pillbox", "Gun Turret", "Flak Turret", "Rifle Infantry", "Rocket Infantry", "Ore Miner",
            "Lancer Tank", "Mauler Tank", "Vulture Bomber"];
        string[] GuideNames() => Enumerable.Range(0, list.ItemCount).Select(i => list.GetItemText(i).Split("  [")[0]).ToArray();
        Check(GuideNames().SequenceEqual(orderedGuide), "BB-D34 all guide entries follow sidebar category and card order");
        await Click(FindButton(guide, "FilterUnits"));
        Check(GuideNames().SequenceEqual(orderedGuide.Skip(9)), "BB-D34 unit filter preserves sidebar order");
        await Click(FindButton(guide, "FilterBuildings"));
        Check(GuideNames().SequenceEqual(orderedGuide.Take(9)), "BB-D34 building filter preserves sidebar order");
        await Click(FindButton(guide, "FilterAll"));
        // Every actual field guide entry's live detail layout, not just the first one.
        for (int i = 0; i < list.ItemCount; i++)
        {
            list.Select(i);
            list.EmitSignal(ItemList.SignalName.ItemSelected, (long)i);
            await Frames(2);
            Fit(guide, "field guide " + i);
        }
        list.Select(0);
        list.EmitSignal(ItemList.SignalName.ItemSelected, 0L);
        await Frames();
        await Capture("guide", size, mode);
        await Click(FindButton(guide, "FieldGuideBack"));

        missions.Select(0);
        missions.EmitSignal(ItemList.SignalName.ItemSelected, 0L);
        await Frames();
        await Click(FindButton(start, "StartMission"));
        var briefing = (MissionBriefingOverlay)start.FindChild("MissionBriefingOverlay", true, false)!;
        Check(briefing.Visible, "mission briefing page open");
        Fit(briefing, "briefing");
        await Capture("briefing", size, mode);
        await Click(FindButton(briefing, "BriefingBack"));
        start.QueueFree();
        await Frames(4);
    }

    private async Task Goals(Vector2I size, UiTextSize mode)
    {
        SkirmishLaunch.Select(new SkirmishChoice("switchyard", "easy", 2026, MissionId: "first_shift"));
        var sim = GD.Load<PackedScene>(SkirmishLaunch.MatchScene).Instantiate<SimDriver>();
        GetTree().Root.AddChild(sim);
        sim.SetProcess(false);
        sim.Audio.SetPaused(true);
        await Frames(5);
        GetViewport().Disable3D = true;
        var goal = sim.GetNode<MissionGoalOverlay>("MissionGoalOverlay");
        Check(goal.Visible && sim.CurrentSnapshot.Mission is not null, "actual mission goal overlay visible");
        Fit(goal, "mission goals");
        await Capture("goals", size, mode);
        sim.QueueFree();
        await Frames(4);
        GetViewport().Disable3D = false;
    }

    private async Task MatchPages(Vector2I size, UiTextSize mode)
    {
        SkirmishLaunch.Select(new SkirmishChoice("proving_ground", "normal", 2026));
        var sim = GD.Load<PackedScene>(SkirmishLaunch.MatchScene).Instantiate<SimDriver>();
        GetTree().Root.AddChild(sim);
        sim.SetProcess(false);
        sim.Audio.SetPaused(true);
        await Frames(4);
        GetViewport().Disable3D = true;
        var world = (SimWorld)typeof(SimDriver).GetField("_world", Private)!.GetValue(sim)!;
        var camera = sim.GetNode<OrthoCamera>("Camera3D");
        camera.SetProcess(false);
        var sidebar = sim.GetNode<SidebarUI>("Sidebar/SidebarPanel");
        var pause = sim.GetNode<PauseOverlay>("PauseOverlay");
        float cameraSize = camera.Size;
        int tick = world.CurrentTick;
        ulong hash = world.ComputeStateHash();
        for (int i = 0; i < TabKeys.Length; i++)
        {
            await KeyPress(TabKeys[i]);
            var tab = sidebar.FindChildren("*", "Button", true, false).OfType<Button>()
                .Single(b => b.Text.Split('\n')[0] == TabNames[i]);
            Check(tab.ButtonPressed, $"{TabNames[i]} selected by actual key");
            var grid = (GridContainer)typeof(SidebarUI).GetField("_grid", Private)!.GetValue(sidebar)!;
            var cards = grid.GetChildren().OfType<Control>()
                .Select(w => w.GetChildren().OfType<Button>().Single()).ToArray();
            if (mode == UiTextSize.Large && cards.Length > 0)
            {
                // No reveal/scroll of an individual card: count what actually fits at
                // the start of the catalog, clipped by both scroll areas and the screen.
                var scrolls = ScrollParents(cards[0]).ToArray();
                foreach (var scroll in scrolls) scroll.ScrollVertical = 0;
                GetViewport().GuiGetFocusOwner()?.ReleaseFocus();
                await Frames(4);
                var visible = GetViewport().GetVisibleRect();
                foreach (var scroll in scrolls) visible = visible.Intersection(scroll.GetGlobalRect());
                int complete = cards.Count(c => visible.Encloses(c.GetGlobalRect().Grow(-1)));
                Check(complete >= System.Math.Min(2, cards.Length),
                    $"BB-D33 {TabNames[i]} {size}: {complete}/{cards.Length} full cards initially visible (need {System.Math.Min(2, cards.Length)}), clip {visible}, first {cards[0].GetGlobalRect()}");
            }
            foreach (var card in cards)
            {
                await Reveal((Control)card.GetParent());
                // The nearest scrolling container has a viewport tall enough for a complete card;
                // the outer scroll can move that viewport, not the match camera.
                foreach (var scroll in ScrollParents(card)) scroll.EnsureControlVisible(card);
                await Frames();
                var scrolls = ScrollParents(card).ToArray();
                Check(scrolls.Length >= 1 && scrolls[0].Size.Y + 1 >= card.Size.Y,
                    $"{TabNames[i]} complete card can scroll into view");
                Check(card.GetGlobalRect().End.X <= sidebar.GetGlobalRect().End.X + 1,
                    $"{TabNames[i]} card fits fixed sidebar width");
                Check(GetViewport().GetVisibleRect().Encloses(card.GetGlobalRect().Grow(-1)),
                    $"{TabNames[i]} entire selected card is on screen after scrolling");
                Fit(card, "card " + card.Text.Split('\n')[0]);
                var compact = card.GetNode<Control>("LargeCardContent");
                var badge = card.GetNode<Panel>("CardHotkey");
                string name = card.Text.Split('\n')[0];
                if (mode == UiTextSize.Large)
                {
                    var icon = compact.GetNode<TextureRect>("LargeCardIcon");
                    var label = compact.GetNode<Label>("LargeCardName");
                    var price = compact.GetNode<Label>("LargeCardPrice");
                    var status = card.GetChildren().OfType<Label>().Single();
                    var progress = card.GetChildren().OfType<ProgressBar>().Single();
                    var rect = card.GetGlobalRect();
                    Check(compact.Visible && icon.Texture is not null && card.Icon is null &&
                          label.Text == name && price.Text == card.Text.Split('\n')[1],
                        $"BB-D33 {name}: actual icon/name/price retained");
                    Check(new Control[] { icon, label, price, badge, status, progress }.All(c =>
                            rect.Encloses(c.GetGlobalRect().Grow(-.5f))),
                        $"BB-D33 {name}: all compact regions inside button");
                    Check(icon.GetGlobalRect().End.X <= label.GetGlobalRect().Position.X &&
                          label.GetGlobalRect().End.Y <= price.GetGlobalRect().Position.Y &&
                          price.GetGlobalRect().End.X <= badge.GetGlobalRect().Position.X &&
                          status.GetGlobalRect().End.X <= price.GetGlobalRect().Position.X &&
                          icon.GetGlobalRect().End.Y <= status.GetGlobalRect().Position.Y &&
                          new Control[] { price, badge, status }.All(c =>
                            c.GetGlobalRect().End.Y <= progress.GetGlobalRect().Position.Y),
                        $"BB-D33 {name}: image left, name/key/price right, status and progress separate");
                    Check(label.GetThemeFontSize("font_size") == TextSizePreferences.Scaled(13) &&
                          price.GetThemeFontSize("font_size") == TextSizePreferences.Scaled(13),
                        $"BB-D33 {name}: 125 percent card text");
                }
                else
                {
                    var content = card.GetNode<Control>("NormalCardContent");
                    var icon = content.GetNode<TextureRect>("NormalCardIcon");
                    var label = content.GetNode<Label>("NormalCardName");
                    var price = content.GetNode<Label>("NormalCardPrice");
                    var progress = card.GetChildren().OfType<ProgressBar>().Single();
                    Check(!compact.Visible && content.Visible && icon.Texture is not null && card.CustomMinimumSize.Y == 96 &&
                          badge.Position.IsEqualApprox(new Vector2(2, 2)) && badge.Size.IsEqualApprox(new Vector2(17, 18)),
                        "BB-D34 original normal card height, icon and key region preserved");
                    Check(label.Text == name && price.Text == card.Text.Split('\n')[1] &&
                          label.Position.Y == 32 && price.Position.Y == 72 &&
                          label.GetGlobalRect().End.Y <= price.GetGlobalRect().Position.Y &&
                          price.GetGlobalRect().End.Y <= progress.GetGlobalRect().Position.Y,
                        "BB-D34 independent fixed normal price, full name and progress regions");
                }
                var statusRegion = card.GetChildren().OfType<Label>().Single();
                var priceRegion = mode == UiTextSize.Large ? compact.GetNode<Label>("LargeCardPrice") :
                    card.GetNode<Label>("NormalCardContent/NormalCardPrice");
                Check(!statusRegion.GetGlobalRect().Grow(1).Intersects(badge.GetGlobalRect()) &&
                      !statusRegion.GetGlobalRect().Grow(1).Intersects(priceRegion.GetGlobalRect()),
                    "BB-D34 status, key and price have separate regions");
                if (statusRegion.Text == "LOCKED")
                {
                    Check(statusRegion.GetVisibleLineCount() == statusRegion.GetLineCount() &&
                          statusRegion.Size.X >= statusRegion.GetCombinedMinimumSize().X,
                        "BB-D34 LOCKED text fits its reserved area");
                }
            }
            if (cards.Length > 0)
            {
                await Reveal((Control)cards[0].GetParent());
                GetViewport().GuiGetFocusOwner()?.ReleaseFocus();
                await Frames();
            }
            Check(sidebar.GetGlobalRect().Size.X <= 241, $"sidebar width unchanged: {sidebar.GetGlobalRect()}, min {sidebar.GetCombinedMinimumSize()}");
            Fit(sidebar, "sidebar " + TabNames[i]);
            await Capture(TabNames[i].ToLowerInvariant(), size, mode);
        }
        Check(world.CurrentTick == tick && world.ComputeStateHash() == hash && camera.Size == cameraSize,
            "text layout, keyboard tabs and scroll did not change simulation or camera scale");

        // Actual projected playfield at a corner, including drawing only the
        // intersections of original edges with the map rectangle.
        var rectangle = new Rect2(0, 0, 10, 10);
        Vector2 edgeStart = new(-5, 2), edgeEnd = new(5, 8);
        Check(Minimap.ClipViewEdge(rectangle, ref edgeStart, ref edgeEnd) && edgeStart.IsEqualApprox(new Vector2(0, 5)) &&
              edgeEnd.IsEqualApprox(new Vector2(5, 8)), "BB-D34 diagonal crosses left edge without bending");
        edgeStart = new(-3, -1); edgeEnd = new(-3, 9);
        Check(!Minimap.ClipViewEdge(rectangle, ref edgeStart, ref edgeEnd), "BB-D34 wholly outside line not painted");
        edgeStart = new(-5, 5); edgeEnd = new(15, 5);
        Check(Minimap.ClipViewEdge(rectangle, ref edgeStart, ref edgeEnd) && edgeStart.IsEqualApprox(new Vector2(0, 5)) &&
            edgeEnd.IsEqualApprox(new Vector2(10, 5)), "BB-D34 crossing both edges clipped exactly");
        edgeStart = new(2, 3); edgeEnd = new(8, 9);
        Check(Minimap.ClipViewEdge(rectangle, ref edgeStart, ref edgeEnd) && edgeStart.IsEqualApprox(new Vector2(2, 3)) &&
            edgeEnd.IsEqualApprox(new Vector2(8, 9)), "BB-D34 inside line unchanged");
        var originalFocus = (Vector3)typeof(OrthoCamera).GetField("_focusPoint", Private)!.GetValue(camera)!;
        camera.FocusOnWorldPosition(Vector3.Zero, setAsHome: false);
        var corners = new Vector3[4];
        Check(camera.TryGetGroundViewCorners(corners) && corners.Any(c => c.X < 0 || c.Z < 0), "BB-D34 camera actually projects outside map");
        var map = new Rect2(0, 0, world.Map.Width, world.Map.Height);
        int visibleEdges = 0;
        for (int e = 0; e < 4; e++)
        {
            Vector2 from = new(corners[e].X, corners[e].Z);
            Vector2 to = new(corners[(e + 1) % 4].X, corners[(e + 1) % 4].Z);
            edgeStart = from; edgeEnd = to;
            if (!Minimap.ClipViewEdge(map, ref edgeStart, ref edgeEnd)) continue;
            visibleEdges++;
            Check(map.Grow(.001f).HasPoint(edgeStart) && map.Grow(.001f).HasPoint(edgeEnd) &&
                Mathf.Abs((edgeStart - from).Cross(to - from)) < .01f &&
                Mathf.Abs((edgeEnd - from).Cross(to - from)) < .01f,
                "BB-D34 actual visible projected edge remains collinear and inside map");
        }
        Check(visibleEdges > 0 && world.ComputeStateHash() == hash, "BB-D34 camera clip does not mutate simulation");
        await Reveal((Minimap)sidebar.FindChild("Minimap", true, false)!);
        await Capture("minimap-edge", size, mode, "BB_D34_SCREENSHOTS");
        camera.FocusOnWorldPosition(originalFocus, setAsHome: false);

        if (mode == UiTextSize.Large)
        {
            await KeyPress(Key.F1);
            var power = sidebar.FindChildren("*", "Button", true, false).OfType<Button>()
                .First(b => b.Text.StartsWith("Power Plant"));
            var mouseCommands = new List<ISimCommand>();
            var keyCommands = new List<ISimCommand>();
            Check(world.CommandQueue.Count == 0, "BB-D33 initial command queue empty");
            await Click(power);
            world.CommandQueue.DrainInto(mouseCommands);
            await KeyPress(Key.Z);
            world.CommandQueue.DrainInto(keyCommands);
            Check(mouseCommands.Count == 1 && mouseCommands[0] is QueueBuildCommand { PlayerId: 1, DefId: "power_plant" } &&
                mouseCommands.SequenceEqual(keyCommands), "BB-D33 actual compact card click equals Z shortcut");
            Check(world.CurrentTick == tick && world.ComputeStateHash() == hash,
                "BB-D33 checking the same commands did not advance simulation");
        }

        async Task<Rect2[]> ReservedRects()
        {
            var grid = (GridContainer)typeof(SidebarUI).GetField("_grid", Private)!.GetValue(sidebar)!;
            var cards = grid.GetChildren().OfType<Control>()
                .Select(w => w.GetChildren().OfType<Button>().Single()).ToArray();
            foreach (var scroll in ScrollParents(cards[0])) scroll.ScrollVertical = 0;
            GetViewport().GuiGetFocusOwner()?.ReleaseFocus();
            await Frames(4);
            return new[] {
                ((Control)sidebar.FindChild("PowerWarningSlot", true, false)!).GetGlobalRect(),
                ((Control)sidebar.FindChild("AttackAlertSlot", true, false)!).GetGlobalRect()
            }.Concat(cards.Take(2).Select(c => c.GetGlobalRect())).ToArray();
        }
        Rect2[]? reservedBefore = mode == UiTextSize.Large ? await ReservedRects() : null;

        // Actual power draw on the real local world, not a fabricated warning string.
        var footprint = world.Rules.GetBuilding("barracks").Footprint;
        var buildSpot = Enumerable.Range(1, world.Map.Height - footprint.Y - 1)
            .SelectMany(y => Enumerable.Range(1, world.Map.Width - footprint.X - 1).Select(x => new Int2(x, y)))
            .First(t => Enumerable.Range(0, footprint.Y).All(y => Enumerable.Range(0, footprint.X)
                .All(x => world.Map.IsPassable(t + new Int2(x,y)))));
        world.SpawnBuildingDirect(1, "barracks", buildSpot);
        foreach (var plant in world.Buildings.Where(b => b.OwnerId == 1 && b.Def.Power > 0).ToArray())
            world.EnqueueCommand(new SellBuildingCommand(1, plant.Id));
        // Advance through the live recording driver. This layout fixture later
        // resumes the match for its real defeat; a direct World.Step would skip
        // the save session's tick boundary. The actual power state is unchanged.
        sim._Process(1.0 / sim.Rules.Sim.TickRateHz);
        await Frames();
        var warning = (Label)sidebar.FindChild("PowerWarning", true, false)!;
        Check(world.GetPlayer(1).IsLowPower && warning.Visible, "actual newly powered demand creates shortfall warning");
        await Reveal(warning);
        Fit(sidebar, "power warning");
        if (reservedBefore is not null)
            Check(reservedBefore.SequenceEqual(await ReservedRects()),
                "BB-D33 power warning leaves reserved spaces and card positions stable");
        await Capture("power-warning", size, mode);

        // Produce a real viewer-safe alert through the existing tracker from previous/current own health snapshots.
        var view = sim.CurrentSnapshot;
        var ownBuilding = view.Buildings.First(u => u.OwnerId == 1 && u.Hp > 1);
        var hurt = view with { Buildings = view.Buildings.Select(u => u.Id == ownBuilding.Id ? u with { Hp = u.Hp - 1 } : u).ToArray(),
            CurrentTick = view.CurrentTick + 1 };
        sim.AttackAlerts.Observe(view, hurt, sim.PresentationTick);
        typeof(SimDriver).GetField("_snapshot", Private)!.SetValue(sim, hurt);
        await Frames();
        var alert = (Label)sidebar.FindChild("AttackAlertLabel", true, false)!;
        await Reveal(alert);
        Check(alert.Text != "MINIMAP · click / drag", "actual tracker alert displayed");
        Fit(sidebar, "alert sidebar");
        if (reservedBefore is not null)
            Check(reservedBefore.SequenceEqual(await ReservedRects()),
                "BB-D33 attack alert leaves reserved spaces and card positions stable");
        await Capture("alert", size, mode);
        await KeyPress(Key.F1);
        var powerCard = sidebar.FindChildren("*", "Button", true, false).OfType<Button>().First(b => b.Text.StartsWith("Power Plant"));
        await Reveal((Control)powerCard.GetParent());
        await Frames(4);
        var tooltip = (Control)sidebar.FindChild("SidebarExplanation", true, false)!;
        Check(tooltip.Visible, "actual focused card tooltip");
        Fit(tooltip, "tooltip");
        await Capture("alert-tooltip", size, mode);
        GetViewport().GuiGetFocusOwner()?.ReleaseFocus();
        typeof(SimDriver).GetField("_snapshot", Private)!.SetValue(sim, world.CreateSnapshotForPlayer(1));

        sim.OpenPauseMenu();
        await Frames();
        Check(pause.Visible && GetTree().Paused, "pause page displayed");
        Fit(pause, "pause");
        await Capture("pause", size, mode);
        foreach (string name in new[] { "Settings", "Controls", "FieldGuide" })
        {
            await Click(FindButton(pause, name));
            var page = (Control)pause.FindChild(name + "Page", true, false)!;
            Check(page.Visible, "pause " + name + " visible");
            Fit(page, "pause " + name);
            if (name == "Settings")
            {
                ulong pausedHash = world.ComputeStateHash();
                int pausedTick = world.CurrentTick;
                float pausedCamera = camera.Size;
                await SetSize((SettingsPage)page, mode == UiTextSize.Normal ? UiTextSize.Large : UiTextSize.Normal);
                await SetSize((SettingsPage)page, mode);
                Check(GetTree().Paused && world.ComputeStateHash() == pausedHash && world.CurrentTick == pausedTick &&
                    camera.Size == pausedCamera, "live pause size toggles preserve simulation and camera");
                Fit(page, "pause settings after live toggles");
                await Capture("pause-settings", size, mode);
            }
            await KeyPress(Key.Escape);
            await Frames();
            Check(pause.Visible && GetTree().Paused, "page returns to pause");
        }
        await KeyPress(Key.Escape);
        await Frames();
        Check(!pause.Visible && !GetTree().Paused, "actual match resumed");
        // The menu resume re-enabled audio. This layout-only fixture must not leave a
        // real-time defeat cue active when fixed-fps rendering finishes and tears down.
        sim.Audio.SetPaused(true);
        // Real loss, through the existing authoritative sell commands, shows the result stats page.
        foreach (var b in sim.CurrentSnapshot.Buildings.Where(b => b.OwnerId == 1).ToArray())
            sim.SubmitCommand(new SellBuildingCommand(1, b.Id));
        sim._Process(1.0 / sim.Rules.Sim.TickRateHz);
        await Frames(5);
        var result = sim.GetNode<MatchOverlay>("MatchOverlay");
        Check(result.Visible && sim.CurrentSnapshot.Match.Phase == MatchPhase.Ended, "real match result visible");
        Fit(result, "results");
        await Reveal(FindButton(result, "PlayAgain"));
        await Capture("results", size, mode);
        sim.QueueFree();
        await Frames(4);
        GetViewport().Disable3D = false;
    }

    private async void Run()
    {
        try
        {
            ProcessMode = ProcessModeEnum.Always;
            // Only an isolated user-data directory is passed by the CI invocation.
            if (System.Environment.GetEnvironmentVariable("BB_D29_ISOLATED_SETTINGS") != "1")
                throw new InvalidOperationException("isolated settings directory required");
            string[] args = OS.GetCmdlineUserArgs();
            if (args.Contains("--bb-d29-write"))
            {
                TextSizePreferences.Save(UiTextSize.Large);
                Check(TextSizePreferences.Load() == UiTextSize.Large, "large saved");
                GD.Print("BB-D29 SETTINGS WRITE OK");
                GetTree().Quit();
                return;
            }
            if (args.Contains("--bb-d29-read"))
            {
                Check(TextSizePreferences.Current == UiTextSize.Large, "large recalled in fresh process");
                GD.Print("BB-D29 SETTINGS READ OK");
                GetTree().Quit();
                return;
            }
            using (var cfg = new ConfigFile())
            {
                cfg.Load("user://settings.cfg");
                cfg.SetValue("d29-smoke", "sentinel", "preserve");
                Check(cfg.Save("user://settings.cfg") == Error.Ok, "isolated fixture settings written");
            }
            foreach (var size in new[] { new Vector2I(1280,720), new Vector2I(1920,1080) })
            {
                if (DisplayServer.GetName() == "headless") GetWindow().ContentScaleAspect = Window.ContentScaleAspectEnum.Keep;
                else GetWindow().Size = size;
                await Frames(4);
                foreach (var mode in Enum.GetValues<UiTextSize>())
                {
                    await StartPages(size, mode);
                    await Goals(size, mode);
                    await MatchPages(size, mode);
                }
            }
            TextSizePreferences.Save(UiTextSize.Normal);
            await SmokeSceneCleanup.Finish(this);
            GD.Print("BB-D29 TEXT SIZE SMOKE OK");
            GetTree().Quit();
        }
        catch (Exception e)
        {
            GD.PushError($"BB-D29 SMOKE FAILED: {e}");
            GetTree().Paused = false;
            GetTree().Quit(1);
        }
    }
}
