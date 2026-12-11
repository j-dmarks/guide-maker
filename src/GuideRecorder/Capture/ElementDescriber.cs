using System.Windows;
using System.Windows.Automation;

namespace GuideRecorder.Capture;

/// <summary>What UI Automation could tell us about the thing that was clicked.</summary>
/// <param name="Bounds">Screen rectangle to highlight.</param>
/// <param name="InWebPage">The click landed inside a web page (a Document in a browser).</param>
/// <param name="PageBounds">Screen rectangle of the outermost web page, when <paramref name="InWebPage"/>.</param>
/// <param name="ContainerName">For an option picked from a drop-down list: the drop-down's name.</param>
public sealed record ElementInfo(string? Name, ControlType? ControlType, Rect Bounds, bool IsPassword,
    bool InWebPage, Rect? PageBounds, string? ContainerName = null);

/// <summary>Where the click happened, as far as the recorder can tell from window handles.</summary>
/// <param name="ChromiumPopup">Screen bounds of a Chromium pop-up (e.g. an open &lt;select&gt; list) that was clicked.</param>
public readonly record struct ClickContext(bool IsBrowser, bool IsChromiumContent, Rect? ChromiumPopup = null);

/// <summary>
/// Uses Windows UI Automation to find the control under the mouse and turn it into a
/// human-readable instruction such as: Click the "Save" button.
/// Call from a background thread (never from the mouse hook itself).
/// </summary>
public static class ElementDescriber
{
    private static readonly ControlType[] Meaningful =
    {
        ControlType.Button, ControlType.SplitButton, ControlType.MenuItem, ControlType.Hyperlink,
        ControlType.TabItem, ControlType.CheckBox, ControlType.RadioButton, ControlType.ComboBox,
        ControlType.ListItem, ControlType.TreeItem, ControlType.DataItem, ControlType.Edit,
        ControlType.HeaderItem, ControlType.Slider, ControlType.Spinner
    };

    // Inner parts of a control that should be described as their parent (e.g. the text inside a button).
    private static readonly ControlType[] Fragments =
    {
        ControlType.Text, ControlType.Image, ControlType.Pane, ControlType.Custom, ControlType.Group,
        ControlType.Thumb
    };

    /// <summary>Optional diagnostics sink (e.g. Debug.WriteLine) for tuning descriptions.</summary>
    public static Action<string>? Log { get; set; }

    private static string Show(AutomationElement? e)
    {
        if (e is null) return "(null)";
        try { return $"{e.Current.ControlType.ProgrammaticName.Replace("ControlType.", "")}('{e.Current.Name}') {e.Current.BoundingRectangle}"; }
        catch { return "(gone)"; }
    }

    private static bool Is(ControlType? t, ControlType[] set) => t is not null && Array.IndexOf(set, t) >= 0;

    public static ElementInfo? GetElementAt(int x, int y, ClickContext ctx = default)
    {
        try
        {
            var pt = new Point(x, y);
            AutomationElement? element = null;
            AutomationElement? page = null;

            // Chromium builds its accessibility tree only once something asks for it, so the first query after
            // a browser starts can return a bare "Chrome Legacy Window" pane. Give it a moment and ask again.
            int attempts = ctx.IsChromiumContent ? 6 : 1;
            for (int i = 0; i < attempts; i++)
            {
                element = AutomationElement.FromPoint(pt);
                Log?.Invoke($"FromPoint({x},{y}) attempt {i}: {Show(element)}");
                if (element is null) return null;
                if (ctx.IsChromiumContent) element = ChromiumExactHit(pt, element);
                page = ctx.IsBrowser ? FindOutermostDocument(element) : null;
                if (!ctx.IsChromiumContent || page is not null) break;
                Thread.Sleep(150);
            }
            if (element is null) return null;

            bool inWeb = page is not null;
            Rect? pageBounds = inWeb ? page!.Current.BoundingRectangle : null;

            // An open <select> list in Chrome/Edge is a separate pop-up that UI Automation can't hit-test.
            Log?.Invoke($"context {ctx}, page {pageBounds}");
            if (ctx.ChromiumPopup is { } popup && DescribeSelectPopup(popup, pt, pageBounds) is { } option)
                return option;

            // Browsers often report the whole page (or an unnamed container) for images, labels, toolbars...
            // Walk down from there to the smallest element that contains the point.
            AutomationElementCollection? lastChildren = null;
            if (element.Current.ControlType == ControlType.Document ||
                (!Is(element.Current.ControlType, Meaningful) && string.IsNullOrWhiteSpace(element.Current.Name)))
            {
                (element, lastChildren) = DrillDown(element, pt);
                Log?.Invoke($"drilled to {Show(element)}");
            }

            Rect highlight = element.Current.BoundingRectangle;
            if (inWeb && element.Current.ControlType == ControlType.Text &&
                LabelledControl(element) is { } labelled)
            {
                // Clicking a <label> toggles its checkbox / focuses its field: describe the control instead.
                highlight = Rect.Union(highlight, labelled.Current.BoundingRectangle);
                element = labelled;
            }
            else
            {
                element = PromoteToMeaningfulAncestor(element);
                highlight = element.Current.BoundingRectangle;

                // On web pages, list items, table cells and panels are "named" after all the text inside them
                // (a whole dashboard widget, or a menu header plus its hidden items). Describe the text or
                // control actually under the mouse instead.
                if (inWeb && Is(element.Current.ControlType, Containers))
                {
                    var (inner, _) = DrillDown(element, pt, rawView: true);
                    if (!Automation.Compare(inner, element))
                    {
                        inner = PromoteToMeaningfulAncestor(inner, stopAt: element);
                        if (!string.IsNullOrWhiteSpace(Clean(inner.Current.Name)))
                        {
                            element = inner;
                            highlight = element.Current.BoundingRectangle;
                            Log?.Invoke($"inside container: {Show(element)}");
                        }
                    }
                }

                // Chrome hides <label> text once it names a checkbox, so a click on the words lands on nothing.
                // Use the checkbox / radio button on the same line instead.
                if (inWeb && !Is(element.Current.ControlType, Meaningful) && lastChildren is not null &&
                    NearbyToggle(lastChildren, pt) is { } toggle)
                {
                    element = toggle;
                    highlight = Rect.Union(toggle.Current.BoundingRectangle, new Rect(pt.X - 4, pt.Y - 8, 8, 16));
                }
            }

            Log?.Invoke($"final {Show(element)}");
            var c = element.Current;
            string? name = inWeb && IsLongNamedContainer(element) ? null : Clean(c.Name);
            if (string.IsNullOrEmpty(name) && c.ControlType != ControlType.Edit)
                name = Clean(c.HelpText);
            if (string.IsNullOrEmpty(name))
                name = Clean(GetLabel(element));
            return new ElementInfo(name, c.ControlType, highlight, c.IsPassword, inWeb, pageBounds);
        }
        catch (Exception ex)
        {
            Log?.Invoke("failed: " + ex.Message);
            return null; // UIA can fail for elevated, hung or exotic windows; fall back to a generic step
        }
    }

    /// <summary>
    /// Chromium answers a hit test straight away with a guess based on bounding boxes, which is wrong for
    /// drop-down menus, pop-overs and anything else that overflows its parent (you get the widget underneath).
    /// The same call also starts an exact hit test in the page, whose answer is returned to the *next* query
    /// at that point. So ask again until two answers agree.
    /// </summary>
    private static AutomationElement ChromiumExactHit(Point pt, AutomationElement first)
    {
        // The exact answer usually arrives within ~50 ms, but can take 200+ ms right after a menu opens
        // (the browser first has to receive the updated page tree). Keep asking while the answer is still
        // just "the page" or an unnamed container.
        var current = first;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (clock.ElapsedMilliseconds < 400)
        {
            Thread.Sleep(40);
            var again = AutomationElement.FromPoint(pt);
            if (again is null) break;
            bool same = Automation.Compare(again, current);
            if (!same) Log?.Invoke($"   re-hit at {clock.ElapsedMilliseconds}ms: {Show(again)}");
            current = again;
            if (same && !IsVague(current)) break;
        }
        return current;
    }

    /// <summary>A hit-test answer that's probably Chromium's bounding-box guess rather than the real target.</summary>
    private static bool IsVague(AutomationElement e)
    {
        try
        {
            var type = e.Current.ControlType;
            return type == ControlType.Document || type == ControlType.Pane ||
                   (!Is(type, Meaningful) && string.IsNullOrWhiteSpace(e.Current.Name));
        }
        catch { return false; }
    }

    /// <summary>
    /// Asks Chromium what's under a point without using the answer. Called while the mouse hovers so the
    /// browser's exact hit test is already cached when the click comes.
    /// </summary>
    public static void PrimeHitTest(int x, int y)
    {
        try { AutomationElement.FromPoint(new Point(x, y)); }
        catch { /* best effort */ }
    }

    /// <summary>The top-level web page containing the element (iframes are nested documents), or null.</summary>
    private static AutomationElement? FindOutermostDocument(AutomationElement element)
    {
        var walker = TreeWalker.ControlViewWalker;
        AutomationElement? doc = null;
        var current = element;
        for (int depth = 0; depth < 60 && current is not null && current != AutomationElement.RootElement; depth++)
        {
            if (current.Current.ControlType == ControlType.Document) doc = current;
            current = walker.GetParent(current);
        }
        return doc;
    }

    /// <summary>
    /// Descends to the smallest descendant whose bounds contain the point. Also returns the children
    /// of the last element looked into (none of which contained the point).
    /// </summary>
    /// <param name="rawView">Also look at nodes outside the control view (Chrome hides the text inside layout tables there).</param>
    private static (AutomationElement Best, AutomationElementCollection? LastChildren) DrillDown(AutomationElement root, Point pt,
        bool rawView = false)
    {
        var condition = rawView ? Automation.RawViewCondition : Automation.ControlViewCondition;
        // The cache request's own TreeFilter also filters FindAll, so it must match the view we want.
        var cache = new CacheRequest
        {
            TreeScope = TreeScope.Element, AutomationElementMode = AutomationElementMode.Full, TreeFilter = condition
        };
        cache.Add(AutomationElement.BoundingRectangleProperty);
        cache.Add(AutomationElement.IsOffscreenProperty);

        var best = root;
        AutomationElementCollection? lastChildren = null;
        int visited = 0;
        using (cache.Activate())
        {
            var current = root;
            for (int depth = 0; depth < 40 && visited < 3000; depth++)
            {
                var children = current.FindAll(TreeScope.Children, condition);
                lastChildren = children;
                visited += children.Count;
                AutomationElement? hit = null;
                double hitArea = double.MaxValue;
                foreach (AutomationElement child in children)
                {
                    var r = (Rect)child.GetCachedPropertyValue(AutomationElement.BoundingRectangleProperty);
                    if (r.IsEmpty || !r.Contains(pt)) continue;
                    if ((bool)child.GetCachedPropertyValue(AutomationElement.IsOffscreenProperty)) continue;
                    double area = r.Width * r.Height;
                    if (area < hitArea) { hit = child; hitArea = area; }
                }
                Log?.Invoke($"   drill level {depth}: {children.Count} children, hit {Show(hit)}");
                if (hit is null) break;
                best = current = hit;
            }
        }
        return (best, lastChildren);
    }

    /// <summary>A checkbox or radio button on the same line as the point, a label's distance away.</summary>
    private static AutomationElement? NearbyToggle(AutomationElementCollection candidates, Point pt)
    {
        AutomationElement? best = null;
        double bestDistance = double.MaxValue;
        foreach (AutomationElement c in candidates)
        {
            var type = c.Current.ControlType;
            if (type != ControlType.CheckBox && type != ControlType.RadioButton) continue;
            var r = c.Current.BoundingRectangle;
            if (r.IsEmpty) continue;
            double centerY = r.Top + r.Height / 2;
            if (Math.Abs(centerY - pt.Y) > Math.Max(r.Height, 14)) continue;
            double distance = pt.X >= r.Right ? pt.X - r.Right : r.Left - pt.X; // label after or before the box
            if (distance < 0 || distance > (pt.X >= r.Right ? 300 : 150)) continue;
            if (distance < bestDistance) { best = c; bestDistance = distance; }
        }
        return best;
    }

    /// <summary>
    /// Works out which option was clicked in an open Chromium &lt;select&gt; list: from the drop-down's new
    /// value if it changes, otherwise from the row under the click.
    /// </summary>
    private static ElementInfo? DescribeSelectPopup(Rect popup, Point pt, Rect? pageBounds)
    {
        var focused = AutomationElement.FocusedElement;
        Log?.Invoke($"popup {popup}, focused {Show(focused)}");
        var combo = focused;
        for (int i = 0; i < 4 && combo is not null && combo.Current.ControlType != ControlType.ComboBox; i++)
            combo = TreeWalker.ControlViewWalker.GetParent(combo);
        if (combo is null || combo.Current.ControlType != ControlType.ComboBox) return null;

        var items = combo.FindAll(TreeScope.Descendants,
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem));
        string? byPosition = null;
        Rect row = Rect.Empty;
        if (items.Count is > 0 and <= 20) // longer lists scroll, so the row under the click can't be worked out
        {
            double rowHeight = popup.Height / items.Count;
            int index = Math.Clamp((int)((pt.Y - popup.Top) / rowHeight), 0, items.Count - 1);
            byPosition = Clean(items[index].Current.Name);
            row = new Rect(popup.Left, popup.Top + index * rowHeight, popup.Width, rowHeight);
        }

        // The option is chosen on mouse-up; wait for the value to change.
        string? before = ComboValue(combo), after = before;
        for (int i = 0; i < 8 && after == before; i++)
        {
            Thread.Sleep(100);
            after = ComboValue(combo);
        }
        string? option = after != before ? Clean(after) : byPosition ?? Clean(after);
        if (option is null) return null;
        return new ElementInfo(option, ControlType.ListItem, row, false, true, pageBounds, Clean(combo.Current.Name));
    }

    private static string? ComboValue(AutomationElement combo)
    {
        try
        {
            if (combo.TryGetCurrentPattern(ValuePattern.Pattern, out var vp))
                return ((ValuePattern)vp).Current.Value;
            if (combo.TryGetCurrentPattern(SelectionPattern.Pattern, out var sp) &&
                ((SelectionPattern)sp).Current.GetSelection() is { Length: > 0 } sel)
                return sel[0].Current.Name;
        }
        catch { /* element went away */ }
        return null;
    }

    /// <summary>If a text element is the label of a sibling checkbox/radio/field, returns that control.</summary>
    private static AutomationElement? LabelledControl(AutomationElement text)
    {
        string? label = text.Current.Name?.Trim();
        if (string.IsNullOrEmpty(label)) return null;
        var parent = TreeWalker.ControlViewWalker.GetParent(text);
        if (parent is null) return null;
        foreach (AutomationElement sibling in parent.FindAll(TreeScope.Children, Automation.ControlViewCondition))
        {
            var t = sibling.Current.ControlType;
            if ((t == ControlType.CheckBox || t == ControlType.RadioButton || t == ControlType.Edit || t == ControlType.ComboBox)
                && string.Equals(sibling.Current.Name?.Trim(), label, StringComparison.CurrentCultureIgnoreCase))
                return sibling;
        }
        return null;
    }

    private static readonly ControlType[] Containers =
    {
        ControlType.DataItem, ControlType.ListItem, ControlType.TreeItem, ControlType.Group, ControlType.Pane,
        ControlType.Custom, ControlType.Table, ControlType.List, ControlType.Document
    };

    private static bool IsLongNamedContainer(AutomationElement e) =>
        Is(e.Current.ControlType, Containers) && (Clean(e.Current.Name, int.MaxValue)?.Length ?? 0) > 50;

    private static AutomationElement PromoteToMeaningfulAncestor(AutomationElement element, AutomationElement? stopAt = null)
    {
        if (Is(element.Current.ControlType, Meaningful)) return element;
        if (!Is(element.Current.ControlType, Fragments)) return element;

        var walker = TreeWalker.ControlViewWalker;
        var current = element;
        for (int depth = 0; depth < 8; depth++)
        {
            var parent = walker.GetParent(current);
            if (parent is null || parent == AutomationElement.RootElement) break;
            if (stopAt is not null && Automation.Compare(parent, stopAt)) break;
            var type = parent.Current.ControlType;
            if (type == ControlType.Document || type == ControlType.Window) break; // don't climb out of the page / window
            if (Is(type, Meaningful)) return parent;
            current = parent;
        }
        return element;
    }

    private static string? GetLabel(AutomationElement element)
    {
        try
        {
            var labeledBy = element.Current.LabeledBy;
            return labeledBy?.Current.Name;
        }
        catch { return null; }
    }

    private static string? Clean(string? s) => Clean(s, 70);

    private static string? Clean(string? s, int max)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        // Icon fonts (Font Awesome, Material Icons...) put their glyphs in the Unicode private use area; they show up
        // as "?" or boxes in a description. Drop them, along with replacement characters and invisible formatting.
        var sb = new System.Text.StringBuilder(s.Length);
        for (int i = 0; i < s.Length; i++)
        {
            char ch = s[i];
            if (char.IsHighSurrogate(ch) && i + 1 < s.Length)
            {
                int cp = char.ConvertToUtf32(ch, s[i + 1]);
                if (cp < 0xF0000) sb.Append(ch).Append(s[i + 1]); // planes 15-16 are private use
                i++;
                continue;
            }
            if (ch is >= '\uE000' and <= '\uF8FF' || ch == '\uFFFD') { sb.Append(' '); continue; }
            var cat = char.GetUnicodeCategory(ch);
            if (cat is System.Globalization.UnicodeCategory.Control or System.Globalization.UnicodeCategory.Format
                or System.Globalization.UnicodeCategory.Surrogate) { sb.Append(' '); continue; }
            sb.Append(ch);
        }
        s = string.Join(' ', sb.ToString().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)); // collapse whitespace
        s = s.Replace("\"", "'");
        if (s.Length == 0) return null;
        return max == int.MaxValue ? s : Shorten(s, max);
    }

    /// <summary>Cuts long text at a word boundary.</summary>
    private static string Shorten(string s, int max)
    {
        if (s.Length <= max) return s;
        int cut = s.LastIndexOf(' ', max - 3);
        if (cut < max / 2) cut = max - 3;
        return s[..cut].TrimEnd(' ', ',', '.', ';', ':') + "...";
    }

    public static string Describe(ElementInfo? info, ClickButton button, bool doubleClick, string? appName)
    {
        string verb = doubleClick ? "Double-click" : button switch
        {
            ClickButton.Right => "Right-click",
            ClickButton.Middle => "Middle-click",
            _ => "Click"
        };

        string text;
        string? name = info?.Name;
        var type = info?.ControlType;
        bool web = info?.InWebPage == true;
        bool plainClick = verb == "Click";

        if (type == ControlType.ListItem && !string.IsNullOrEmpty(info?.ContainerName) && !string.IsNullOrEmpty(name) && plainClick)
            text = $"Select \"{name}\" from the \"{info!.ContainerName}\" drop-down";
        else if (type == ControlType.Document && web)
            text = $"{verb} on the page"; // the name would just be the page title
        else if (string.IsNullOrEmpty(name))
            text = type == ControlType.Edit ? $"{verb} in the text field" : $"{verb} here";
        else if (type == ControlType.Button || type == ControlType.SplitButton)
            text = $"{verb} the \"{name}\" button";
        else if (type == ControlType.MenuItem)
            text = $"{verb} \"{name}\" in the menu";
        else if (type == ControlType.Hyperlink)
            text = $"{verb} the \"{Shorten(name, 60)}\" link";
        else if (type == ControlType.TabItem)
            text = $"{verb} the \"{name}\" tab";
        else if (type == ControlType.Edit)
            text = $"{verb} in the \"{name}\" field";
        else if (type == ControlType.CheckBox)
            text = $"{verb} the \"{name}\" checkbox";
        else if (type == ControlType.RadioButton)
            text = plainClick ? $"Select the \"{name}\" option" : $"{verb} the \"{name}\" option";
        else if (type == ControlType.ComboBox)
            text = $"{verb} the \"{name}\" drop-down";
        else if (type == ControlType.HeaderItem)
            text = $"{verb} the \"{name}\" column header";
        else if (type == ControlType.Image)
            text = $"{verb} the \"{name}\" image";
        else if (type == ControlType.Text && name.Length > 40)
            text = $"{verb} the text \"{Shorten(name, 40)}\"";
        else if (!web && plainClick && (type == ControlType.ListItem || type == ControlType.TreeItem || type == ControlType.DataItem))
            text = $"Select \"{name}\"";
        else
            text = $"{verb} \"{name}\"";

        if (!string.IsNullOrEmpty(appName))
            text += $" in {appName}";
        return text + ".";
    }
}
