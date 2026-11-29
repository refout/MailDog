using System.Collections.ObjectModel;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using MailDog.Contracts.Dto;
using MailDog.UI.Services;

namespace MailDog.UI.ViewModels;

public sealed partial class AccountViewModel : ObservableObject
{
    public AccountViewModel(AccountDto account, Func<string, Task<byte[]?>>? avatarSource = null)
    {
        Id = account.Id;
        _avatarSource = avatarSource;
        Apply(account);
    }

    public string Id { get; }

    /// <summary>账户主标题：显示名与邮箱相同时退回邮箱类型，避免两行重复地址。</summary>
    public string Title => string.IsNullOrWhiteSpace(DisplayName)
        || string.Equals(DisplayName.Trim(), Email, StringComparison.OrdinalIgnoreCase)
            ? ProviderText
            : DisplayName;

    public bool CanReauthorize => Provider == MailProvider.Outlook;

    /// <summary>该账户下的文件夹（树的第二级）。</summary>
    public ObservableCollection<FolderViewModel> Folders { get; } = [];

    /// <summary>最近一次拉取头像时的账户身份，账户没变就不重复请求。</summary>
    private string _avatarKey = string.Empty;

    /// <summary>需要授权的头像由它向 Engine 要字节；其它服务商走公网地址，用不到。</summary>
    private readonly Func<string, Task<byte[]?>>? _avatarSource;

    /// <summary>上一轮没取到头像时的重试时间，避免每次刷新账户都去问一遍。</summary>
    private DateTimeOffset _avatarRetryAt;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title))]
    private string _email = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title))]
    private string _displayName = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanReauthorize))]
    private MailProvider _provider;

    [ObservableProperty]
    private AccountServerDto? _server;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title))]
    private string _providerText = string.Empty;

    [ObservableProperty]
    private string _initial = "?";

    /// <summary>服务商给出的账户头像；为 null 时界面显示 <see cref="Initial"/>。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAvatarImage))]
    [NotifyPropertyChangedFor(nameof(ShowInitial))]
    private Bitmap? _avatarImage;

    public bool HasAvatarImage => AvatarImage is not null;

    public bool ShowInitial => AvatarImage is null;

    [ObservableProperty]
    private string _statusText = string.Empty;

    [ObservableProperty]
    private IBrush _statusBrush = Brushes.Gray;

    [ObservableProperty]
    private bool _isExpanded;

    [ObservableProperty]
    private bool _isDefault;

    public bool HasFolders => Folders.Count > 0;

    public void NotifyFoldersChanged() => OnPropertyChanged(nameof(HasFolders));

    /// <summary>瞬态同步进度，只用于左侧账户树的提示与工具提示；设置页不绑定。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSyncStatus))]
    private string? _syncStatus;

    public bool HasSyncStatus => !string.IsNullOrEmpty(SyncStatus);

    [ObservableProperty]
    private bool _isDeleteConfirmVisible;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDeleteError))]
    private string? _deleteError;

    public bool HasDeleteError => !string.IsNullOrEmpty(DeleteError);

    [ObservableProperty]
    private bool _isDeleting;

    /// <summary>
    /// 用最新账户数据原地更新。刷新账户列表时复用同一实例，
    /// 避免设置页卡片与左侧账户树被整批重建而闪烁、丢滚动位置。
    /// </summary>
    public void Apply(AccountDto account)
    {
        Email = account.Email;
        DisplayName = account.DisplayName;
        Provider = account.Provider;
        Server = account.Server;
        ProviderText = account.Provider switch
        {
            MailProvider.Outlook => "Outlook",
            MailProvider.Custom => "自定义",
            _ => "QQ 邮箱"
        };

        StatusText = account.Status switch
        {
            AccountStatus.AuthRequired => "需重新登录",
            AccountStatus.ProtocolBlocked => "邮箱协议受限",
            AccountStatus.Offline => "离线",
            AccountStatus.Error => "同步失败",
            _ => "已连接"
        };

        StatusBrush = new SolidColorBrush(account.Status switch
        {
            AccountStatus.Ok => Color.Parse("#0F7B0F"),
            AccountStatus.AuthRequired => Color.Parse("#9D5D00"),
            AccountStatus.ProtocolBlocked => Color.Parse("#9D5D00"),
            _ => Color.Parse("#8A8A8A")
        });

        var initialSource = string.IsNullOrWhiteSpace(DisplayName) ? Email : DisplayName;
        Initial = string.IsNullOrWhiteSpace(initialSource)
            ? "?"
            : initialSource[..1].ToUpperInvariant();

        RefreshAvatar(account);
    }

    /// <summary>
    /// 拉一次账户头像。账户身份没变时：已经有图就不再请求，没图也要等重试间隔过了再问，
    /// 免得每次账户列表刷新都打一次 Engine。拿不到就保持首字母，不提示、不影响账户状态。
    /// </summary>
    private void RefreshAvatar(AccountDto account)
    {
        var key = string.Concat(account.Id, "|", account.Provider.ToString(), "|", account.Email);
        if (string.Equals(_avatarKey, key, StringComparison.Ordinal)
            && (AvatarImage is not null || DateTimeOffset.UtcNow < _avatarRetryAt))
        {
            return;
        }

        _avatarKey = key;
        _avatarRetryAt = DateTimeOffset.UtcNow.AddMinutes(1);
        _ = LoadAvatarAsync(account, key);
    }

    private async Task LoadAvatarAsync(AccountDto account, string key)
    {
        Bitmap? bitmap;
        try
        {
            bitmap = await AccountAvatarService.LoadAsync(
                account.Id,
                account.Provider,
                account.Email,
                _avatarSource);
        }
        catch
        {
            return;
        }

        if (!string.Equals(_avatarKey, key, StringComparison.Ordinal))
        {
            return;
        }

        if (bitmap is not null)
        {
            _avatarRetryAt = DateTimeOffset.MinValue;
        }

        if (Dispatcher.UIThread.CheckAccess())
        {
            AvatarImage = bitmap;
            return;
        }

        Dispatcher.UIThread.Post(() =>
        {
            if (string.Equals(_avatarKey, key, StringComparison.Ordinal))
            {
                AvatarImage = bitmap;
            }
        });
    }
}
