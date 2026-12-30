using CommunityToolkit.Mvvm.ComponentModel;

namespace MailDog.UI.ViewModels;

/// <summary>Agent 权限里的单个邮箱开关；勾选状态变化时通知宿主 ViewModel 回写策略。</summary>
public sealed partial class CliAccountPermissionViewModel : ObservableObject
{
    private readonly Action _changed;
    private bool _suppress;

    public CliAccountPermissionViewModel(string email, string displayText, Action changed)
    {
        Email = email;
        DisplayText = displayText;
        _changed = changed;
    }

    public string Email { get; }

    public string DisplayText { get; }

    [ObservableProperty]
    private bool _isAllowed;

    [ObservableProperty]
    private bool _canEdit;

    public void SetAllowedSilently(bool value)
    {
        _suppress = true;

        try
        {
            IsAllowed = value;
        }
        finally
        {
            _suppress = false;
        }
    }

    partial void OnIsAllowedChanged(bool value)
    {
        if (!_suppress)
        {
            _changed();
        }
    }
}