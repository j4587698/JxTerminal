using System;
using AwAUI.UI;

namespace JxTerminal.Ui;

/// <summary>Focus helpers for composite controls whose focusable element sits below the root.</summary>
public static class ElementFocus
{
    /// <summary>Focuses the first descendant (or the element itself) matching <paramref name="match"/>.</summary>
    public static bool FocusFirst(Element? root, Func<Element, bool> match)
    {
        var target = Find(root, match);
        return target != null && target.Focus();
    }

    /// <summary>Focuses the native text box inside an Arc <c>Input</c> / <c>PasswordField</c>.</summary>
    public static bool FocusTextInput(Element? root)
        => FocusFirst(root, e => e.Tag is "input" or "textarea");

    /// <summary>Focuses the drawing surface of an Arc <c>TerminalView</c>.</summary>
    public static bool FocusTerminalSurface(Element? root)
        => FocusFirst(root, e => e.GetAttribute("data-slot") == "arc-terminal-surface");

    private static Element? Find(Element? element, Func<Element, bool> match)
    {
        if (element == null) return null;
        if (match(element)) return element;
        foreach (var child in element.Children)
        {
            var found = Find(child, match);
            if (found != null) return found;
        }
        return null;
    }
}
