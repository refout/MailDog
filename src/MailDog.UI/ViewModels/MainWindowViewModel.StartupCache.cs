using MailDog.Contracts.Dto;
using MailDog.UI.Services;

namespace MailDog.UI.ViewModels;

public sealed partial class MainWindowViewModel
{
    private const int SnapshotBodyLimit = 128 * 1024;
    private StartupSnapshot? _startupSnapshot;
    private bool _hasStartupSnapshot;
    private bool _firstScopeLoaded;
    private CancellationTokenSource? _snapshotSaveCts;

    /// <summary>没有本地快照且尚未完成首次邮件范围加载时，用骨架页替代空白三栏。</summary>
    public bool IsStartupOverlayVisible => !_hasStartupSnapshot && !_firstScopeLoaded && !HasError;

    private void MarkFirstScopeLoaded()
    {
        if (_firstScopeLoaded)
        {
            return;
        }

        _firstScopeLoaded = true;
        OnPropertyChanged(nameof(IsStartupOverlayVisible));
    }

    private void LoadStartupSnapshotAppearance()
    {
        _startupSnapshot = StartupSnapshotService.Load();
        if (_startupSnapshot is null)
        {
            return;
        }

        _suppressAutoSave = true;
        try
        {
            Theme = _startupSnapshot.Theme;
            Density = ThemeService.IsNormalDensity(_startupSnapshot.Density) ? "normal" : "compact";
            ThemeIndex = _startupSnapshot.Theme switch
            {
                "light" => 1,
                "dark" => 2,
                _ => 0
            };
            MaterialIndex = _startupSnapshot.Material switch
            {
                "mica" when IsMicaAvailable => 1,
                "acrylic" when IsAcrylicAvailable => 2,
                _ => 0
            };
            BackgroundColorHex = _startupSnapshot.BackgroundColor ?? string.Empty;
            BackgroundOpacity = _startupSnapshot.BackgroundOpacity;
        }
        finally
        {
            _suppressAutoSave = false;
        }
    }

    private void RestoreStartupSnapshotContent()
    {
        var snapshot = _startupSnapshot;
        if (snapshot is null
            || snapshot.AppLockEnabled
            || snapshot.Accounts.Length == 0
            || snapshot.Messages.Length == 0)
        {
            return;
        }

        _suppressSelectionHandlers = true;
        try
        {
            foreach (var entry in snapshot.Accounts)
            {
                if (string.IsNullOrWhiteSpace(entry.Account.Id))
                {
                    continue;
                }

                var account = new AccountViewModel(entry.Account, id => _engine.GetAccountAvatarAsync(id))
                {
                    IsDefault = entry.IsDefault
                };
                ApplyFolders(account, entry.Folders);
                Accounts.Add(account);
            }

            if (Accounts.Count == 0)
            {
                return;
            }

            SelectedAccount = Accounts.FirstOrDefault();
            if (SelectedAccount is not null)
            {
                SelectedAccount.IsExpanded = true;
            }

            foreach (var folder in Accounts.SelectMany(account => account.Folders))
            {
                Folders.Add(folder);
                _foldersById[folder.Id] = folder;
                _folderRoles[folder.Id] = folder.Role;
            }

            RecalculateUnifiedCounts();
            SelectedUnifiedFolder = UnifiedFolders.FirstOrDefault();
            UpdateActiveStates();

            _allMessages.Clear();
            Messages.Clear();
            foreach (var item in snapshot.Messages)
            {
                var viewModel = new MailSummaryViewModel(item);
                viewModel.ApplyContact(FindManualContact(item.FromAddress));
                viewModel.ShowSelection = IsSelectionMode;
                viewModel.ShowPreview = ShowMessagePreview;
                viewModel.SearchQuery = SearchText.Trim();
                viewModel.PropertyChanged += OnMessagePropertyChanged;
                _allMessages.Add(viewModel);
                Messages.Add(viewModel);
            }

            FolderTitle = string.IsNullOrWhiteSpace(snapshot.FolderTitle) ? "所有收件箱" : snapshot.FolderTitle;
            SelectedMessage = snapshot.SelectedMessageId is { } selectedId
                ? Messages.FirstOrDefault(message => message.Id == selectedId) ?? Messages.FirstOrDefault()
                : Messages.FirstOrDefault();

            if (SelectedMessage is { } selected)
            {
                Reader.Reset();
                Reader.Subject = string.IsNullOrWhiteSpace(selected.Subject) ? "（无主题）" : selected.Subject;
                Reader.SenderLine = string.IsNullOrWhiteSpace(selected.SecondarySenderAddress)
                    ? selected.Sender
                    : $"{selected.Sender} <{selected.SenderAddress}>";
                Reader.SenderName = selected.Sender;
                Reader.SenderAddress = selected.SecondarySenderAddress;
                Reader.AvatarInitial = selected.AvatarInitial;
                Reader.AvatarBrush = selected.AvatarBrush;
                Reader.AvatarImage = selected.AvatarImage;
                Reader.DateText = selected.Date.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
                Reader.PlainText = string.IsNullOrWhiteSpace(snapshot.SelectedBodyPlain)
                    ? "正在从 MailDog 后台加载邮件正文…"
                    : snapshot.SelectedBodyPlain;
                Reader.CopyText = snapshot.SelectedBodyPlain ?? string.Empty;
                Reader.UseHtml = false;
                Reader.IsFromCache = true;
                Reader.Error = null;
            }

            HasMore = false;
            IsEmpty = false;
            _hasStartupSnapshot = true;
            OnPropertyChanged(nameof(IsStartupOverlayVisible));
        }
        finally
        {
            _suppressSelectionHandlers = false;
        }
    }

    private void ScheduleStartupSnapshotSave()
    {
        if (_disposed)
        {
            return;
        }

        _snapshotSaveCts?.Cancel();
        _snapshotSaveCts?.Dispose();
        var cancellation = new CancellationTokenSource();
        _snapshotSaveCts = cancellation;
        _ = SaveStartupSnapshotAfterDelayAsync(cancellation.Token);
    }

    private async Task SaveStartupSnapshotAfterDelayAsync(CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(600, cancellationToken);
            if (!cancellationToken.IsCancellationRequested)
            {
                SaveStartupSnapshotNow();
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void SaveStartupSnapshotNow()
    {
        if (_disposed)
        {
            return;
        }

        if (_savedAppLockEnabled || IsAppLocked)
        {
            StartupSnapshotService.Delete();
            return;
        }

        if (!string.IsNullOrWhiteSpace(SearchText)
            || _searchResultIds is not null
            || Accounts.Count == 0
            || Messages.Count == 0)
        {
            return;
        }

        try
        {
            var bodyPlain = _currentBody?.MessageId == SelectedMessage?.Id
                ? TruncateSnapshotText(Reader.CopyText)
                : _startupSnapshot?.SelectedMessageId == SelectedMessage?.Id
                    ? _startupSnapshot?.SelectedBodyPlain
                    : null;

            var snapshot = new StartupSnapshot
            {
                Version = 1,
                AppLockEnabled = false,
                Theme = Theme,
                Density = Density,
                Material = Material,
                BackgroundColor = BackgroundColorHex,
                BackgroundOpacity = BackgroundOpacity,
                Accounts = Accounts.Select(account => new StartupAccountSnapshot
                {
                    IsDefault = account.IsDefault,
                    Account = new AccountDto
                    {
                        Id = account.Id,
                        Provider = account.Provider,
                        Email = account.Email,
                        DisplayName = account.DisplayName,
                        Server = account.Server,
                        Status = AccountStatus.Ok
                    },
                    Folders = account.Folders.Select(folder => new FolderDto
                    {
                        Id = folder.Id,
                        AccountId = folder.AccountId,
                        Name = folder.Name,
                        FullName = folder.FullName,
                        Role = folder.Role,
                        UnreadCount = folder.UnreadCount
                    }).ToArray()
                }).ToArray(),
                Messages = Messages.Take(80).Select(message => new MailSummaryDto
                {
                    Id = message.Id,
                    FolderId = message.FolderId,
                    AccountId = message.AccountId,
                    Subject = message.Subject,
                    FromName = message.SenderName,
                    FromAddress = message.SenderAddress,
                    Preview = message.Preview,
                    Date = message.Date,
                    Flags = (message.IsRead ? MailFlags.Seen : MailFlags.None)
                            | (message.IsFlagged ? MailFlags.Flagged : MailFlags.None),
                    HasAttachments = message.HasAttachments,
                    Size = message.Size,
                    ThreadKey = message.ThreadKey
                }).ToArray(),
                SelectedMessageId = SelectedMessage?.Id,
                SelectedFolderId = SelectedFolder?.Id,
                FolderTitle = FolderTitle,
                SelectedBodyPlain = bodyPlain
            };
            StartupSnapshotService.Save(snapshot);
            _startupSnapshot = snapshot;
        }
        catch
        {
            // 快照失败不影响正常使用。
        }
    }

    private static string? TruncateSnapshotText(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        return text.Length <= SnapshotBodyLimit ? text : text[..SnapshotBodyLimit];
    }
}