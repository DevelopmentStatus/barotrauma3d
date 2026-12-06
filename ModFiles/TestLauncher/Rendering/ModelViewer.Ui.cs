using System.Globalization;
using System.Reflection;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;

namespace Barotrauma3D.Rendering;

/// <summary>The model viewer's list, buttons and readout, drawn with the game's own GUI fonts.</summary>
internal sealed partial class ModelViewer
{
    private enum WidgetKind { Label, Button, Search, Header, Row }

    private sealed record Widget(WidgetKind Kind, Rectangle Area, string Text, bool Active = false, bool Enabled = true,
        Action? Click = null, bool Large = false, Entry? Entry = null);

    private readonly List<Widget> widgets = [];
    private readonly List<(string? Header, int Count, Entry? Entry)> rows = [];
    private readonly HashSet<string> expanded = new(StringComparer.Ordinal);
    private string search = "";
    private bool searchFocused;
    private float listScroll;
    private Rectangle panel, listArea, searchArea;
    private int rowHeight = 20, pad = 8;
    private MouseState previousMouse;
    private KeyboardState previousKeys;
    private bool orbiting, panning;

    private static readonly Color PanelColour = new(17, 19, 23);
    private static readonly Color Accent = new(52, 112, 196);
    private static readonly Color ButtonColour = new(40, 44, 52);
    private static readonly Color TextColour = new(222, 224, 228);
    private static readonly Color DimText = new(140, 145, 152);
    private static readonly RasterizerState Scissor = new() { Name = "Barotrauma3D.ViewerScissor", CullMode = CullMode.None, ScissorTestEnable = true };

    // GUI.DrawString and GUIFont.MeasureString, by reflection (as WorldMarkers does).
    private object? smallFont, largeFont, noUpperCase;
    private MethodInfo? drawString, measureString, localize;
    private string? textFailure;
    private readonly Dictionary<(object Font, string Text), Vector2> measured = [];

    private void InitText()
    {
        if (drawString is not null || textFailure is not null) { return; }
        try
        {
            Type Get(string name) => game.GetType($"Barotrauma.{name}", throwOnError: true)!;
            Type gui = Get("GUI"), style = Get("GUIStyle"), font = Get("GUIFont"), localized = Get("LocalizedString"), upper = Get("ForceUpperCase");
            smallFont = AccessTools.Field(style, "SmallFont").GetValue(null)!;
            largeFont = AccessTools.Field(style, "SubHeadingFont")?.GetValue(null) ?? AccessTools.Field(style, "Font")?.GetValue(null) ?? smallFont;
            noUpperCase = Enum.Parse(upper, "No");
            localize = AccessTools.Method(localized, "op_Implicit", [typeof(string)]);
            measureString = AccessTools.Method(font, "MeasureString", [localized, typeof(bool)]);
            drawString = AccessTools.Method(gui, "DrawString", [typeof(SpriteBatch), typeof(Vector2), typeof(string),
                typeof(Color), typeof(Color?), typeof(int), font, upper]) ?? throw new MissingMethodException(gui.FullName, "DrawString");
        }
        catch (Exception error)
        {
            textFailure = error.GetBaseException().Message;
            drawString = null;
            TestLog.Write($"Model viewer: the game's fonts are unavailable, so the viewer has no text. {error}");
        }
    }

    private Vector2 Measure(string text, bool large = false)
    {
        object? font = large ? largeFont : smallFont;
        if (font is null || measureString is null || localize is null) { return new Vector2(text.Length * 8f, 16f); }
        if (measured.TryGetValue((font, text), out Vector2 size)) { return size; }
        if (measured.Count > 4000) { measured.Clear(); }
        try { size = (Vector2)measureString.Invoke(font, [localize.Invoke(null, [text]), false])!; }
        catch (Exception) { size = new Vector2(text.Length * 8f, 16f); }
        return measured[(font, text)] = size;
    }

    private void Text(SpriteBatch target, string text, Vector2 at, Color colour, bool large = false)
    {
        if (drawString is null || text.Length == 0) { return; }
        drawString.Invoke(null, [target, new Vector2(MathF.Round(at.X), MathF.Round(at.Y)), text, colour, null, 0,
            large ? largeFont : smallFont, noUpperCase]);
    }

    private IEnumerable<Entry> Filtered() =>
        search.Length == 0 ? Catalog() : Catalog().Where(e => e.Search.Contains(search, StringComparison.Ordinal));

    private void BuildRows()
    {
        rows.Clear();
        foreach (IGrouping<string, Entry> group in Filtered().GroupBy(e => e.Category))
        {
            var entries = group.ToList();
            rows.Add((group.Key, entries.Count, null));
            if (search.Length > 0 || expanded.Contains(group.Key))
            {
                foreach (Entry entry in entries) { rows.Add((null, 0, entry)); }
            }
        }
    }

    /// <summary>Opens the selection's category and scrolls the list so its row shows.</summary>
    private void RevealSelection()
    {
        if (selected is null) { return; }
        expanded.Add(selected.Category);
        BuildRows();
        int index = rows.FindIndex(r => ReferenceEquals(r.Entry, selected));
        if (index < 0 || listArea.Height <= 0) { return; }
        float top = index * rowHeight, bottom = top + rowHeight;
        if (top < listScroll) { listScroll = top; }
        else if (bottom > listScroll + listArea.Height) { listScroll = bottom - listArea.Height; }
    }

    private void Layout(int width, int height)
    {
        widgets.Clear();
        rowHeight = Math.Max((int)MathF.Ceiling(Measure("Ag").Y * 1.3f), 14);
        pad = Math.Max(rowHeight * 2 / 5, 4);
        int panelWidth = (int)Math.Clamp(width * 0.22f, 280f, 480f);
        panel = new Rectangle(0, 0, panelWidth, height);

        int y = pad;
        Vector2 title = Measure("Model viewer", large: true);
        widgets.Add(new Widget(WidgetKind.Label, new Rectangle(pad, y, (int)title.X, (int)title.Y), "Model viewer", Large: true));
        y += (int)title.Y + pad / 2;
        BuildRows();
        int matches = rows.Where(r => r.Header is not null).Sum(r => r.Count);
        string count = search.Length == 0 ? $"{matches} models" : $"{matches} of {Catalog().Count} match";
        widgets.Add(new Widget(WidgetKind.Label, new Rectangle(pad, y, panelWidth - 2 * pad, rowHeight), count));
        y += rowHeight;
        searchArea = new Rectangle(pad, y, panelWidth - 2 * pad, rowHeight * 6 / 5);
        widgets.Add(new Widget(WidgetKind.Search, searchArea, search, Active: searchFocused, Click: () => { }));
        y += searchArea.Height + pad;
        listArea = new Rectangle(0, y, panelWidth, Math.Max(height - y - pad, rowHeight));
        listScroll = Math.Clamp(listScroll, 0f, Math.Max(0f, rows.Count * rowHeight - listArea.Height));
        int first = Math.Max((int)(listScroll / rowHeight), 0);
        for (int i = first; i < rows.Count; i++)
        {
            int top = listArea.Y + i * rowHeight - (int)listScroll;
            if (top > listArea.Bottom) { break; }
            var area = new Rectangle(0, top, panelWidth, rowHeight);
            (string? header, int entries, Entry? entry) = rows[i];
            if (header is not null)
            {
                bool open = search.Length > 0 || expanded.Contains(header);
                string key = header;
                widgets.Add(new Widget(WidgetKind.Header, area, $"{(open ? "-" : "+")} {header} ({entries})", Active: open,
                    Click: () => { if (!expanded.Remove(key)) { expanded.Add(key); } }));
            }
            else if (entry is not null)
            {
                Entry pick = entry;
                widgets.Add(new Widget(WidgetKind.Row, area, entry.Label, Active: ReferenceEquals(entry, selected),
                    Click: () => Select(pick), Entry: entry));
            }
        }

        // Toolbar: buttons flow left to right across the top of the view and wrap.
        int x = panelWidth + pad;
        y = pad;
        int buttonHeight = rowHeight * 6 / 5;
        void Wrap(int needed)
        {
            if (x + needed > width - pad && x > panelWidth + pad)
            {
                x = panelWidth + pad;
                y += buttonHeight + pad / 2;
            }
        }
        void Label(string text)
        {
            int w = (int)Measure(text).X + pad / 2;
            Wrap(w);
            widgets.Add(new Widget(WidgetKind.Label, new Rectangle(x, y + (buttonHeight - rowHeight) / 2, w, rowHeight), text));
            x += w + pad / 2;
        }
        void Button(string text, bool active, Action click, bool enabled = true)
        {
            int w = (int)Measure(text).X + pad * 2;
            Wrap(w);
            widgets.Add(new Widget(WidgetKind.Button, new Rectangle(x, y, w, buttonHeight), text, active, enabled, click));
            x += w + pad / 3;
        }
        void Gap() => x += pad * 2;

        Label("Lighting");
        Button("Unlit", lighting == Lighting.Unlit, () => lighting = Lighting.Unlit);
        Button("Studio", lighting == Lighting.Studio, () => lighting = Lighting.Studio);
        Button("Game lights", lighting == Lighting.Game, () => lighting = Lighting.Game, lampFailure is null);
        Gap();
        if (shown is { } model && (model.Levels.Count > 1 || model.Entry.IsCreature))
        {
            Label("LOD");
            Button("Auto", forcedLod is null, () => forcedLod = null);
            for (int n = 0; n <= 3; n++)
            {
                int level = n;
                Button(level.ToString(CultureInfo.InvariantCulture), forcedLod == level, () => forcedLod = level, model.Levels.Any(l => l.Number == level));
            }
            Gap();
        }
        Button("Spin", spin, () => spin = !spin);
        Button("Wireframe", wireframe, () => wireframe = !wireframe);
        Button("Bounds", showBounds, () => showBounds = !showBounds);
        Gap();
        Button("Reset view", false, ResetView);
        Button("Close (Esc)", false, Close);
        if (shown is { Pieces.Length: > 1 } split)
        {
            x = width;
            Wrap(int.MaxValue / 2);
            Label("Piece");
            Button("<", false, () => SetPiece(piece <= 0 ? split.Pieces.Length - 1 : piece - 1));
            Label(piece < 0 ? $"all {split.Pieces.Length}" : $"{piece + 1}/{split.Pieces.Length}  {split.Pieces[piece]}");
            Button(">", false, () => SetPiece(piece >= split.Pieces.Length - 1 ? 0 : piece + 1));
            Button("All", piece < 0, () => SetPiece(-1));
        }
    }

    private void HandleInput(float delta, Viewport screen)
    {
        MouseState mouse = Mouse.GetState();
        KeyboardState keys = Keyboard.GetState();
        Point at = mouse.Position;
        bool overPanel = panel.Contains(at);
        bool overUi = overPanel || widgets.Any(w => w.Kind is WidgetKind.Button && w.Area.Contains(at));

        if (mouse.LeftButton == ButtonState.Pressed && previousMouse.LeftButton == ButtonState.Released)
        {
            Widget? hit = widgets.LastOrDefault(w => w.Click is not null && w.Enabled && w.Area.Contains(at) &&
                (w.Kind is not (WidgetKind.Row or WidgetKind.Header) || listArea.Contains(at)));
            searchFocused = hit?.Kind == WidgetKind.Search;
            hit?.Click!();
        }

        if (mouse.RightButton == ButtonState.Pressed && previousMouse.RightButton == ButtonState.Released && !overUi) { orbiting = true; }
        if (mouse.RightButton == ButtonState.Released) { orbiting = false; }
        if (mouse.MiddleButton == ButtonState.Pressed && previousMouse.MiddleButton == ButtonState.Released && !overUi) { panning = true; }
        if (mouse.MiddleButton == ButtonState.Released) { panning = false; }
        Point moved = at - previousMouse.Position;
        if (orbiting)
        {
            yaw -= moved.X * 0.006f;
            pitch = Math.Clamp(pitch + moved.Y * 0.006f, MathHelper.ToRadians(-80f), MathHelper.ToRadians(89f));
        }
        if (panning)
        {
            Vector3 forward = Vector3.Normalize(Focus() - Eye());
            Vector3 right = Vector3.Normalize(Vector3.Cross(forward, Vector3.Up));
            Vector3 up = Vector3.Cross(right, forward);
            float scale = 2f * distance * MathF.Tan(FieldOfView * 0.5f) / Math.Max(screen.Height, 1);
            pan += (-moved.X * right + moved.Y * up) * scale;
        }
        int wheel = mouse.ScrollWheelValue - previousMouse.ScrollWheelValue;
        if (wheel != 0)
        {
            if (overPanel) { listScroll -= wheel / 120f * rowHeight * 3f; }
            else
            {
                float radius = Radius();
                distance = Math.Clamp(distance * MathF.Pow(0.88f, wheel / 120f), radius * 0.15f, radius * 120f);
            }
        }

        foreach (Keys key in keys.GetPressedKeys())
        {
            if (previousKeys.IsKeyDown(key)) { continue; }
            if (searchFocused) { TypeKey(key, keys); continue; }
            switch (key)
            {
                case Keys.Escape: Close(); break;
                case Keys.F: ResetView(); break;
                case Keys.Space: spin = !spin; break;
                case Keys.Up: Step(-1); break;
                case Keys.Down: Step(1); break;
                case Keys.Left when shown is { Pieces.Length: > 1 }: SetPiece(piece <= 0 ? shown.Pieces.Length - 1 : piece - 1); break;
                case Keys.Right when shown is { Pieces.Length: > 1 }: SetPiece(piece >= shown.Pieces.Length - 1 ? 0 : piece + 1); break;
                case Keys.PageUp: listScroll -= listArea.Height * 0.9f; break;
                case Keys.PageDown: listScroll += listArea.Height * 0.9f; break;
            }
        }
        previousMouse = mouse;
        previousKeys = keys;
    }

    private void TypeKey(Keys key, KeyboardState keys)
    {
        bool shift = keys.IsKeyDown(Keys.LeftShift) || keys.IsKeyDown(Keys.RightShift);
        char? c = key switch
        {
            >= Keys.A and <= Keys.Z => (char)('a' + (key - Keys.A)),
            >= Keys.D0 and <= Keys.D9 => (char)('0' + (key - Keys.D0)),
            >= Keys.NumPad0 and <= Keys.NumPad9 => (char)('0' + (key - Keys.NumPad0)),
            Keys.Space => ' ',
            Keys.OemMinus or Keys.Subtract => shift ? '_' : '-',
            Keys.OemPeriod or Keys.Decimal => '.',
            Keys.OemQuestion or Keys.Divide => '/',
            _ => null,
        };
        if (c is { } typed && search.Length < 40) { search += typed; listScroll = 0f; }
        else if (key == Keys.Back && search.Length > 0) { search = search[..^1]; listScroll = 0f; }
        else if (key == Keys.Escape) { searchFocused = false; }
        else if (key == Keys.Enter)
        {
            searchFocused = false;
            if (Filtered().FirstOrDefault() is { } first) { Select(first); RevealSelection(); }
        }
    }

    /// <summary>Up/Down: the previous or next model in the list as filtered.</summary>
    private void Step(int direction)
    {
        var list = Filtered().ToList();
        if (list.Count == 0) { return; }
        int index = selected is null ? -1 : list.IndexOf(selected);
        int next = index < 0 ? 0 : Math.Clamp(index + direction, 0, list.Count - 1);
        if (next == index) { return; }
        Select(list[next]);
        RevealSelection();
    }

    private void Fill(SpriteBatch target, Rectangle area, Color colour) => target.Draw(white!, area, colour);

    private void Outline(SpriteBatch target, Rectangle area, Color colour)
    {
        Fill(target, new Rectangle(area.X, area.Y, area.Width, 1), colour);
        Fill(target, new Rectangle(area.X, area.Bottom - 1, area.Width, 1), colour);
        Fill(target, new Rectangle(area.X, area.Y, 1, area.Height), colour);
        Fill(target, new Rectangle(area.Right - 1, area.Y, 1, area.Height), colour);
    }

    private void DrawOverlay(GraphicsDevice graphics, Viewport screen)
    {
        SpriteBatch sprites = batch!;
        sprites.Begin(SpriteSortMode.Deferred, BlendState.Opaque, SamplerState.LinearClamp, DepthStencilState.None, RasterizerState.CullNone);
        sprites.Draw(target!, new Rectangle(0, 0, screen.Width, screen.Height), Color.White);
        sprites.End();

        Point mouse = Mouse.GetState().Position;
        sprites.Begin(SpriteSortMode.Deferred, BlendState.NonPremultiplied, SamplerState.LinearClamp, DepthStencilState.None, RasterizerState.CullNone);
        Fill(sprites, panel, PanelColour * 0.96f);
        Fill(sprites, new Rectangle(panel.Right - 1, 0, 1, panel.Height), new Color(60, 64, 72));
        foreach (Widget widget in widgets)
        {
            Rectangle a = widget.Area;
            bool hover = a.Contains(mouse) && widget.Enabled && widget.Click is not null;
            switch (widget.Kind)
            {
                case WidgetKind.Label:
                    Text(sprites, widget.Text, new Vector2(a.X, a.Y), widget.Large ? TextColour : DimText, widget.Large);
                    break;
                case WidgetKind.Search:
                    Fill(sprites, a, new Color(9, 10, 12));
                    Outline(sprites, a, widget.Active ? Accent : new Color(66, 70, 78));
                    string shownText = search.Length > 0 ? search + (widget.Active && Environment.TickCount64 / 500 % 2 == 0 ? "_" : "")
                        : widget.Active ? "_" : "Search (click, then type)";
                    Text(sprites, shownText, new Vector2(a.X + pad / 2, a.Y + (a.Height - rowHeight) / 2 + 2), search.Length > 0 || widget.Active ? TextColour : DimText);
                    break;
                case WidgetKind.Button:
                    Color fill = !widget.Enabled ? ButtonColour * 0.45f : widget.Active ? Accent : hover ? new Color(58, 64, 76) : ButtonColour;
                    Fill(sprites, a, fill);
                    Vector2 size = Measure(widget.Text);
                    Text(sprites, widget.Text, new Vector2(a.X + (a.Width - size.X) / 2, a.Y + (a.Height - size.Y) / 2),
                        widget.Enabled ? TextColour : DimText * 0.7f);
                    break;
            }
        }
        DrawInfo(sprites, screen);
        sprites.End();

        // The list, clipped to its area.
        graphics.ScissorRectangle = listArea;
        sprites.Begin(SpriteSortMode.Deferred, BlendState.NonPremultiplied, SamplerState.LinearClamp, DepthStencilState.None, Scissor);
        foreach (Widget widget in widgets)
        {
            Rectangle a = widget.Area;
            bool hover = a.Contains(mouse) && listArea.Contains(mouse);
            if (widget.Kind == WidgetKind.Header)
            {
                Fill(sprites, a, hover ? new Color(44, 48, 58) : new Color(30, 33, 40));
                Text(sprites, widget.Text, new Vector2(a.X + pad, a.Y + 1), TextColour);
            }
            else if (widget.Kind == WidgetKind.Row)
            {
                if (widget.Active) { Fill(sprites, a, Accent); }
                else if (hover) { Fill(sprites, a, new Color(38, 42, 50)); }
                Text(sprites, widget.Text, new Vector2(a.X + pad * 2, a.Y + 1), widget.Active ? Color.White : TextColour);
            }
        }
        sprites.End();
    }

    private void DrawInfo(SpriteBatch sprites, Viewport screen)
    {
        var lines = new List<(string Text, Color Colour)>();
        if (textFailure is not null) { return; }
        if (shown is { } model)
        {
            Level level = CurrentLevel();
            lines.Add((model.Source, DimText));
            if (model.Levels.Count > 1 || model.Entry.IsCreature)
            {
                lines.Add(($"Levels: {string.Join("   ", model.Levels.Select(l => $"LOD{l.Number} {l.Triangles:N0}"))}", TextColour));
                string how = forcedLod is { } f
                    ? model.Levels.Any(l => l.Number == f) ? $"Pinned to LOD{f}" : $"LOD{f} has no file; showing LOD{level.Number}"
                    : !CharacterModels.LodEnabled ? "Auto, but creature LOD is off in game (:3d lod on)"
                    : $"Auto: {lastPixels:F0} px radius on screen; LOD1/2/3 below {string.Join(" / ", CharacterModels.LodPixels.Select(p => p.ToString("F0", CultureInfo.InvariantCulture)))} px";
                lines.Add(($"Drawing LOD{level.Number} ({level.Triangles:N0} triangles). {how}", TextColour));
            }
            else
            {
                var visible = level.Parts.Where(p => piece < 0 || p.Piece == piece).ToList();
                lines.Add(($"{visible.Sum(p => p.Triangles):N0} triangles, {visible.Count} material{(visible.Count == 1 ? "" : "s")}", TextColour));
            }
            BoundingBox box = Bounds();
            Vector3 size = box.Max - box.Min;
            lines.Add((FormattableString.Invariant($"Size {size.X:0.###} x {size.Y:0.###} x {size.Z:0.###} m   Grid {gridSpacing:0.###} m, heavy every {gridSpacing * 5:0.###} m"), TextColour));
            if (lighting == Lighting.Game) { lines.Add(("Game lights: two point lamps (the crosses) over a dark room ambient, through the 3D view's lamp shader", DimText)); }
        }
        if (loadError is not null) { lines.Add(($"Could not load: {loadError}", new Color(240, 110, 100))); }
        else if (shown is null) { lines.Add(("Pick a model from the list (Up/Down steps through it).", TextColour)); }

        int x = panel.Right + pad;
        string titleText = shown is null ? "" : $"{shown.Entry.Category} / {shown.Entry.Label}";
        Vector2 titleSize = titleText.Length > 0 ? Measure(titleText, large: true) : Vector2.Zero;
        int height = lines.Count * rowHeight + (int)titleSize.Y + pad * 2;
        int width = (int)Math.Max(titleSize.X, lines.Count == 0 ? 0 : lines.Max(l => Measure(l.Text).X)) + pad * 2;
        string help = "Right-drag orbit   Middle-drag pan   Wheel zoom   F reset   Space spin   Up/Down next model   Left/Right piece   Esc close";
        Vector2 helpSize = Measure(help);
        int helpY = screen.Height - pad - (int)helpSize.Y;
        int top = helpY - pad - height;
        Fill(sprites, new Rectangle(x, top, width, height), PanelColour * 0.82f);
        int y = top + pad;
        if (titleText.Length > 0)
        {
            Text(sprites, titleText, new Vector2(x + pad, y), Color.White, large: true);
            y += (int)titleSize.Y;
        }
        foreach ((string text, Color colour) in lines)
        {
            Text(sprites, text, new Vector2(x + pad, y), colour);
            y += rowHeight;
        }
        Text(sprites, help, new Vector2(x, helpY), DimText);
    }
}
