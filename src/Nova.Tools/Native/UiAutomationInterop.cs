using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Nova.Tools.Native;

public sealed record UiElementSnapshot(
    string Name,
    string ControlType,
    string AutomationId,
    int CenterX,
    int CenterY,
    int Width,
    int Height,
    bool IsOffscreen);

internal static class UiAutomationInterop
{
    private static readonly Guid ClsidCuiAutomation = new("FF48DBA4-60EF-4201-AA87-54103EEF594E");
    private const int UiaInvokePatternId = 10000;

    [ComImport]
    [Guid("30cbe57d-d9d0-452a-ab13-7ac5ac4825ee")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomation
    {
        [PreserveSig] int CompareElements(IUIAutomationElement el1, IUIAutomationElement el2, out int areSame);
        [PreserveSig] int CompareRuntimeIds(nint runtimeId1, nint runtimeId2, out int areSame);
        [PreserveSig] int GetRootElement(out IUIAutomationElement root);
        [PreserveSig] int ElementFromHandle(nint hwnd, out IUIAutomationElement element);
        [PreserveSig] int ElementFromPoint(long pt, out IUIAutomationElement element);
        [PreserveSig] int GetFocusedElement(out IUIAutomationElement element);
        [PreserveSig] int GetRootElementBuildCache(nint cacheRequest, out IUIAutomationElement root);
        [PreserveSig] int ElementFromHandleBuildCache(nint hwnd, nint cacheRequest, out IUIAutomationElement element);
        [PreserveSig] int ElementFromPointBuildCache(long pt, nint cacheRequest, out IUIAutomationElement element);
        [PreserveSig] int GetFocusedElementBuildCache(nint cacheRequest, out IUIAutomationElement element);
        [PreserveSig] int CreateTreeWalker(nint pCondition, out IUIAutomationTreeWalker walker);
        [PreserveSig] int get_ControlViewWalker(out IUIAutomationTreeWalker walker);
    }

    [ComImport]
    [Guid("4042c624-389c-4afc-a630-91829c6fd550")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationTreeWalker
    {
        [PreserveSig] int GetParentElement(IUIAutomationElement element, out IUIAutomationElement? parent);
        [PreserveSig] int GetFirstChildElement(IUIAutomationElement element, out IUIAutomationElement? first);
        [PreserveSig] int GetLastChildElement(IUIAutomationElement element, out IUIAutomationElement? last);
        [PreserveSig] int GetNextSiblingElement(IUIAutomationElement element, out IUIAutomationElement? next);
    }

    [ComImport]
    [Guid("d22108aa-8835-4d0d-9d31-62b886b42006")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationElement
    {
        [PreserveSig] int SetFocus();
        [PreserveSig] int GetRuntimeId(out nint runtimeId);
        [PreserveSig] int FindFirst(int scope, nint condition, out IUIAutomationElement? found);
        [PreserveSig] int FindAll(int scope, nint condition, out nint found);
        [PreserveSig] int FindFirstBuildCache(int scope, nint condition, nint cacheRequest, out IUIAutomationElement? found);
        [PreserveSig] int FindAllBuildCache(int scope, nint condition, nint cacheRequest, out nint found);
        [PreserveSig] int BuildUpdatedCache(nint cacheRequest, out IUIAutomationElement? updatedElement);
        [PreserveSig] int GetCurrentPropertyValue(int propertyId, out object retVal);
        [PreserveSig] int GetCurrentPropertyValueEx(int propertyId, int ignoreDefaultValue, out object retVal);
        [PreserveSig] int GetCachedPropertyValue(int propertyId, out object retVal);
        [PreserveSig] int GetCachedPropertyValueEx(int propertyId, int ignoreDefaultValue, out object retVal);
        [PreserveSig] int GetCurrentPatternAs(int patternId, ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object? patternObject);
        [PreserveSig] int GetCachedPatternAs(int patternId, ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object? patternObject);
        [PreserveSig] int GetCurrentPattern(int patternId, [MarshalAs(UnmanagedType.IUnknown)] out object? patternObject);
        [PreserveSig] int GetCachedPattern(int patternId, [MarshalAs(UnmanagedType.IUnknown)] out object? patternObject);
        [PreserveSig] int GetCachedParent(out IUIAutomationElement? parent);
        [PreserveSig] int GetCachedChildren(out nint children);
        [PreserveSig] int get_CurrentProcessId(out int retVal);
        [PreserveSig] int get_CurrentControlType(out int retVal);
        [PreserveSig] int get_CurrentLocalizedControlType([MarshalAs(UnmanagedType.BStr)] out string? retVal);
        [PreserveSig] int get_CurrentName([MarshalAs(UnmanagedType.BStr)] out string? retVal);
        [PreserveSig] int get_CurrentAcceleratorKey([MarshalAs(UnmanagedType.BStr)] out string? retVal);
        [PreserveSig] int get_CurrentAccessKey([MarshalAs(UnmanagedType.BStr)] out string? retVal);
        [PreserveSig] int get_CurrentHasKeyboardFocus(out int retVal);
        [PreserveSig] int get_CurrentIsKeyboardFocusable(out int retVal);
        [PreserveSig] int get_CurrentIsEnabled(out int retVal);
        [PreserveSig] int get_CurrentAutomationId([MarshalAs(UnmanagedType.BStr)] out string? retVal);
        [PreserveSig] int get_CurrentClassName([MarshalAs(UnmanagedType.BStr)] out string? retVal);
        [PreserveSig] int get_CurrentHelpText([MarshalAs(UnmanagedType.BStr)] out string? retVal);
        [PreserveSig] int get_CurrentCulture(out int retVal);
        [PreserveSig] int get_CurrentIsControlElement(out int retVal);
        [PreserveSig] int get_CurrentIsContentElement(out int retVal);
        [PreserveSig] int get_CurrentIsPassword(out int retVal);
        [PreserveSig] int get_CurrentNativeWindowHandle(out nint retVal);
        [PreserveSig] int get_CurrentItemType([MarshalAs(UnmanagedType.BStr)] out string? retVal);
        [PreserveSig] int get_CurrentIsOffscreen(out int retVal);
        [PreserveSig] int get_CurrentOrientation(out int retVal);
        [PreserveSig] int get_CurrentFrameworkId([MarshalAs(UnmanagedType.BStr)] out string? retVal);
        [PreserveSig] int get_CurrentIsRequiredForForm(out int retVal);
        [PreserveSig] int get_CurrentItemStatus([MarshalAs(UnmanagedType.BStr)] out string? retVal);
        [PreserveSig] int get_CurrentBoundingRectangle(out Win32Interop.RECT retVal);
    }

    [ComImport]
    [Guid("fb377fbe-8ea6-46d5-9c73-6499642d30ab")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationInvokePattern
    {
        [PreserveSig] int Invoke();
    }

    private static string MapControlTypeName(int controlTypeId) => controlTypeId switch
    {
        50000 => "Button",
        50001 => "Calendar",
        50002 => "CheckBox",
        50003 => "ComboBox",
        50004 => "Edit",
        50005 => "Hyperlink",
        50006 => "Image",
        50007 => "ListItem",
        50008 => "List",
        50009 => "Menu",
        50010 => "MenuBar",
        50011 => "MenuItem",
        50012 => "ProgressBar",
        50013 => "RadioButton",
        50014 => "ScrollBar",
        50015 => "Slider",
        50016 => "Spinner",
        50017 => "StatusBar",
        50018 => "Tab",
        50019 => "TabItem",
        50020 => "Text",
        50021 => "ToolBar",
        50022 => "ToolTip",
        50023 => "Tree",
        50024 => "TreeItem",
        50025 => "Custom",
        50026 => "Group",
        50027 => "Thumb",
        50028 => "DataGrid",
        50029 => "DataItem",
        50030 => "Document",
        50031 => "SplitButton",
        50032 => "Window",
        50033 => "Pane",
        50034 => "Header",
        50035 => "HeaderItem",
        50036 => "Table",
        50037 => "TitleBar",
        50038 => "Separator",
        _ => $"Control({controlTypeId})"
    };

    [SupportedOSPlatform("windows")]
    private static IUIAutomation? CreateAutomation()
    {
        var type = Type.GetTypeFromCLSID(ClsidCuiAutomation);
        return type is null ? null : Activator.CreateInstance(type) as IUIAutomation;
    }

    public static List<UiElementSnapshot> ListElements(nint windowHandle, string? filter = null, int maxResults = 30)
    {
        var results = new List<UiElementSnapshot>();
        if (!OperatingSystem.IsWindows() || windowHandle == nint.Zero)
            return results;

        Win32Interop.EnsurePerMonitorDpiAwareness();
        var uia = CreateAutomation();
        if (uia is null)
            return results;

        if (uia.ElementFromHandle(windowHandle, out var root) != 0 || root is null)
            return results;

        if (uia.get_ControlViewWalker(out var walker) != 0 || walker is null)
            return results;

        var queue = new Queue<IUIAutomationElement>();
        queue.Enqueue(root);
        var visited = 0;
        const int maxVisited = 750;

        while (queue.Count > 0 && visited < maxVisited && results.Count < maxResults)
        {
            var current = queue.Dequeue();
            visited++;

            if (visited > 1)
            {
                var snap = TryReadSnapshot(current);
                if (snap is not null)
                {
                    var matchesFilter = string.IsNullOrWhiteSpace(filter) ||
                                        snap.Name.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                                        snap.AutomationId.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                                        snap.ControlType.Contains(filter, StringComparison.OrdinalIgnoreCase);

                    if (matchesFilter)
                        results.Add(snap);
                }
            }

            if (walker.GetFirstChildElement(current, out var child) == 0 && child is not null)
            {
                var siblingCount = 0;
                while (child is not null && siblingCount < 120)
                {
                    queue.Enqueue(child);
                    siblingCount++;
                    if (walker.GetNextSiblingElement(child, out var next) != 0)
                        break;
                    child = next;
                }
            }
        }

        return results;
    }

    public static (bool Success, string Message, UiElementSnapshot? Matched, IReadOnlyList<string> Suggestions) ClickElement(
        nint windowHandle,
        string elementName,
        string? controlType = null)
    {
        if (!OperatingSystem.IsWindows() || windowHandle == nint.Zero)
            return (false, "UI Automation requires Windows and a valid window handle.", null, []);

        Win32Interop.EnsurePerMonitorDpiAwareness();
        var uia = CreateAutomation();
        if (uia is null)
            return (false, "Could not initialize Windows UI Automation.", null, []);

        if (uia.ElementFromHandle(windowHandle, out var root) != 0 || root is null)
            return (false, "Could not attach UI Automation to the target window.", null, []);

        if (uia.get_ControlViewWalker(out var walker) != 0 || walker is null)
            return (false, "Could not create UI Automation tree walker.", null, []);

        var candidates = new List<(IUIAutomationElement Element, UiElementSnapshot Snapshot, int Score)>();
        var allNames = new List<string>();
        var queue = new Queue<IUIAutomationElement>();
        queue.Enqueue(root);
        var visited = 0;
        const int maxVisited = 900;

        while (queue.Count > 0 && visited < maxVisited)
        {
            var current = queue.Dequeue();
            visited++;

            if (visited > 1)
            {
                var snap = TryReadSnapshot(current);
                if (snap is not null)
                {
                    if (!string.IsNullOrWhiteSpace(snap.Name))
                        allNames.Add(snap.Name);

                    var typeOk = string.IsNullOrWhiteSpace(controlType) ||
                                 snap.ControlType.Equals(controlType.Trim(), StringComparison.OrdinalIgnoreCase);

                    if (typeOk)
                    {
                        var score = ScoreElement(elementName, snap);
                        if (score > 0)
                            candidates.Add((current, snap, score));
                    }
                }
            }

            if (walker.GetFirstChildElement(current, out var child) == 0 && child is not null)
            {
                var siblingCount = 0;
                while (child is not null && siblingCount < 120)
                {
                    queue.Enqueue(child);
                    siblingCount++;
                    if (walker.GetNextSiblingElement(child, out var next) != 0)
                        break;
                    child = next;
                }
            }
        }

        if (candidates.Count == 0)
        {
            var suggestions = AppResolver.FindSuggestions(elementName, allNames, maxCount: 5);
            return (false, $"No UI element matching '{elementName}' was found.", null, suggestions);
        }

        var best = candidates
            .OrderByDescending(c => c.Score)
            .ThenBy(c => c.Snapshot.IsOffscreen ? 1 : 0)
            .First();

        if (!best.Snapshot.IsOffscreen && best.Snapshot.Width > 0 && best.Snapshot.Height > 0)
        {
            Win32Interop.MouseClick(best.Snapshot.CenterX, best.Snapshot.CenterY, "left");
            return (true, $"Clicked '{best.Snapshot.Name}' ({best.Snapshot.ControlType}) at ({best.Snapshot.CenterX}, {best.Snapshot.CenterY}).", best.Snapshot, []);
        }

        if (best.Element.GetCurrentPattern(UiaInvokePatternId, out var patternObj) == 0 && patternObj is IUIAutomationInvokePattern invokePattern)
        {
            if (invokePattern.Invoke() == 0)
                return (true, $"Invoked '{best.Snapshot.Name}' ({best.Snapshot.ControlType}).", best.Snapshot, []);
        }

        return (false, $"Found '{best.Snapshot.Name}', but it is off-screen and does not support InvokePattern.", best.Snapshot, []);
    }

    private static int ScoreElement(string query, UiElementSnapshot snap)
    {
        var q = query.Trim();
        if (string.IsNullOrEmpty(q))
            return 0;

        var score = 0;
        if (snap.Name.Equals(q, StringComparison.OrdinalIgnoreCase) || snap.AutomationId.Equals(q, StringComparison.OrdinalIgnoreCase))
            score = 100;
        else if (snap.Name.StartsWith(q, StringComparison.OrdinalIgnoreCase) || snap.AutomationId.StartsWith(q, StringComparison.OrdinalIgnoreCase))
            score = 80;
        else if (snap.Name.Contains(q, StringComparison.OrdinalIgnoreCase) || snap.AutomationId.Contains(q, StringComparison.OrdinalIgnoreCase))
            score = 60;

        if (score > 0 && snap.ControlType is "Button" or "Edit" or "MenuItem" or "ListItem" or "TabItem" or "CheckBox" or "Hyperlink")
            score += 10;

        return score;
    }

    [SupportedOSPlatform("windows")]
    private static UiElementSnapshot? TryReadSnapshot(IUIAutomationElement el)
    {
        try
        {
            el.get_CurrentName(out var name);
            el.get_CurrentAutomationId(out var autoId);
            el.get_CurrentControlType(out var typeId);
            el.get_CurrentIsOffscreen(out var isOffscreen);
            el.get_CurrentBoundingRectangle(out var rect);

            name = name?.Trim() ?? string.Empty;
            autoId = autoId?.Trim() ?? string.Empty;
            if (string.IsNullOrEmpty(name) && string.IsNullOrEmpty(autoId))
                return null;

            var width = Math.Max(0, rect.Right - rect.Left);
            var height = Math.Max(0, rect.Bottom - rect.Top);
            if (width <= 0 || height <= 0)
                return null;

            var cx = rect.Left + width / 2;
            var cy = rect.Top + height / 2;
            return new UiElementSnapshot(name, MapControlTypeName(typeId), autoId, cx, cy, width, height, isOffscreen != 0);
        }
        catch
        {
            return null;
        }
    }
}
