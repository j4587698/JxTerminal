using System.Threading.Tasks;

namespace JxTerminal.Services.Dialog;

/// <summary>
/// Abstraction for presenting modal dialogs, confirmations, and prompts to the user.
/// Requests are rendered by the markup <c>DialogHost</c>; feature-specific dialogs (connection
/// editor, etc.) are declared in their page's markup instead of being built in code.
/// </summary>
public interface IDialogService
{
    /// <summary>Dismisses the top-most dialog (its pending task resolves as cancelled).</summary>
    void CloseDialog();
    void ShowMessage(string title, string message);
    Task<bool> ShowConfirmAsync(string title, string message, string? confirmText = null, bool danger = false);
    Task<string?> ShowInputAsync(string title, string message, bool isPassword = false, string? defaultValue = null);
    Task<string?> ShowPasswordAsync(string title, string message);
}
