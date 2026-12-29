using System.Collections.ObjectModel;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MailDog.Contracts.Dto;
using MailDog.Contracts.Messages;
using MailDog.UI.Services;

namespace MailDog.UI.ViewModels;

public sealed partial class ContactItemViewModel : ObservableObject, IDisposable
{
    private static readonly Color[] AvatarColors =
    [
        Color.Parse("#0F6CBD"),
        Color.Parse("#8764B8"),
        Color.Parse("#0E7A5F"),
        Color.Parse("#B24745"),
        Color.Parse("#8E562E"),
        Color.Parse("#5C5C5C")
    ];

    public ContactItemViewModel(ContactSuggestionDto contact)
    {
        Contact = contact;
        AvatarBrush = CreateAvatarBrush(contact.Address);
        AvatarInitial = CreateInitial(DisplayName, contact.Address);
        AvatarImage = contact.IsManual && contact.HasAvatar
            ? ContactAvatarStore.Load(contact.Address)
            : null;
    }

    public ContactSuggestionDto Contact { get; }

    public string Email => Contact.Address;

    public string DisplayName => string.IsNullOrWhiteSpace(Contact.Name)
        ? ResolveAddressName(Contact.Address)
        : Contact.Name.Trim();

    public string Note => Contact.Note;

    public bool HasNote => !string.IsNullOrWhiteSpace(Note);

    public bool IsManual => Contact.IsManual;

    public IBrush AvatarBrush { get; }

    public string AvatarInitial { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAvatar))]
    private Bitmap? _avatarImage;

    public bool HasAvatar => AvatarImage is not null;

    public bool Matches(string query)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return true;
        }

        return DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase)
               || Email.Contains(query, StringComparison.OrdinalIgnoreCase)
               || Note.Contains(query, StringComparison.OrdinalIgnoreCase);
    }

    public void Dispose()
    {
        var avatar = AvatarImage;
        AvatarImage = null;
        avatar?.Dispose();
    }

    private static string ResolveAddressName(string address)
    {
        var at = address.IndexOf('@');
        return at > 0 ? address[..at] : address;
    }

    private static string CreateInitial(string name, string address)
    {
        if (!string.IsNullOrWhiteSpace(name))
        {
            return name[..1].ToUpperInvariant();
        }

        return string.IsNullOrWhiteSpace(address) ? "?" : address[..1].ToUpperInvariant();
    }

    private static IBrush CreateAvatarBrush(string address)
    {
        var hash = 0;
        foreach (var character in address)
        {
            hash = unchecked(hash * 31 + character);
        }

        return new SolidColorBrush(AvatarColors[Math.Abs(hash) % AvatarColors.Length]);
    }
}

public sealed partial class ContactsViewModel : ObservableObject
{
    private readonly Func<Task<IReadOnlyList<ContactSuggestionDto>>> _load;
    private readonly Func<SaveContactRequest, Task> _save;
    private readonly Func<string, Task> _delete;
    private readonly Func<Task> _changed;
    private readonly Action _close;
    private readonly List<ContactItemViewModel> _allItems = [];
    private bool _suppressSelection;
    private byte[]? _editorAvatarBytes;
    private bool _avatarRemoved;
    private string? _preferredEmail;

    public ContactsViewModel(
        Func<Task<IReadOnlyList<ContactSuggestionDto>>> load,
        Func<SaveContactRequest, Task> save,
        Func<string, Task> delete,
        Func<Task> changed,
        Action close)
    {
        _load = load;
        _save = save;
        _delete = delete;
        _changed = changed;
        _close = close;
    }

    public ObservableCollection<ContactItemViewModel> Items { get; } = [];

    [ObservableProperty]
    private string _searchText = string.Empty;

    [ObservableProperty]
    private ContactItemViewModel? _selectedItem;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasEditorAvatar))]
    private Bitmap? _editorAvatar;

    [ObservableProperty]
    private string _editorEmail = string.Empty;

    [ObservableProperty]
    private string _editorName = string.Empty;

    [ObservableProperty]
    private string _editorNote = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmailReadOnly))]
    [NotifyPropertyChangedFor(nameof(EditorTitle))]
    [NotifyPropertyChangedFor(nameof(CanDelete))]
    private bool _isNew;

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private string? _statusMessage;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DeleteButtonText))]
    private bool _deleteConfirmPending;

    public bool HasStatusMessage => !string.IsNullOrWhiteSpace(StatusMessage);

    public bool HasEditorAvatar => EditorAvatar is not null;

    public bool IsEmailReadOnly => !IsNew;

    public bool CanDelete => !IsNew && !string.IsNullOrWhiteSpace(EditorEmail);

    public string EditorTitle => IsNew ? "新建联系人" : "编辑联系人";

    public string DeleteButtonText => DeleteConfirmPending ? "确认删除" : "删除联系人";

    public bool IsItemsEmpty => Items.Count == 0;

    public string EmptyTitle => _allItems.Count == 0 ? "还没有保存的联系人" : "没有匹配的联系人";

    public string EmptyHint => _allItems.Count == 0
        ? "点“新建”，或在邮件阅读区点“编辑联系人”快速添加。"
        : "换个姓名、邮箱或备注关键词试试。";

    partial void OnSearchTextChanged(string value) => ApplyFilter();

    partial void OnEditorEmailChanged(string value) => OnPropertyChanged(nameof(CanDelete));

    partial void OnStatusMessageChanged(string? value) => OnPropertyChanged(nameof(HasStatusMessage));

    partial void OnSelectedItemChanged(ContactItemViewModel? value)
    {
        if (_suppressSelection || value is null)
        {
            return;
        }

        LoadEditor(value);
    }

    public async Task LoadAsync()
    {
        IsBusy = true;
        try
        {
            var items = await _load();
            ReplaceAll(items);
        }
        catch (Exception exception)
        {
            StatusMessage = $"联系人加载失败：{exception.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task OpenForEmailAsync(string email, string? fallbackName)
    {
        _preferredEmail = email;
        await LoadAsync();
        var target = _allItems.FirstOrDefault(item =>
            string.Equals(item.Email, email, StringComparison.OrdinalIgnoreCase));
        if (target is not null)
        {
            _suppressSelection = true;
            SelectedItem = target;
            _suppressSelection = false;
            LoadEditor(target);
            return;
        }

        NewContact();
        EditorEmail = email.Trim();
        EditorName = string.IsNullOrWhiteSpace(fallbackName) ? string.Empty : fallbackName.Trim();
    }

    [RelayCommand]
    private void NewContact()
    {
        _suppressSelection = true;
        SelectedItem = null;
        _suppressSelection = false;
        IsNew = true;
        EditorEmail = string.Empty;
        EditorName = string.Empty;
        EditorNote = string.Empty;
        SetEditorAvatar(null);
        _editorAvatarBytes = null;
        _avatarRemoved = false;
        DeleteConfirmPending = false;
        StatusMessage = null;
        OnPropertyChanged(nameof(CanDelete));
        OnPropertyChanged(nameof(IsEmailReadOnly));
        OnPropertyChanged(nameof(EditorTitle));
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        if (IsBusy)
        {
            return;
        }

        var email = EditorEmail.Trim();
        if (email.Length == 0 || !email.Contains('@'))
        {
            StatusMessage = "请输入有效的邮箱地址。";
            return;
        }

        IsBusy = true;
        try
        {
            await _save(new SaveContactRequest
            {
                Email = email,
                Name = EditorName.Trim(),
                Note = EditorNote.Trim(),
                Avatar = _editorAvatarBytes,
                RemoveAvatar = _avatarRemoved
            });
            _preferredEmail = email;
            await _changed();
            await LoadAsync();
            StatusMessage = "联系人已保存。";
        }
        catch (Exception exception)
        {
            StatusMessage = $"保存失败：{exception.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void RequestDelete()
    {
        if (IsBusy || !CanDelete)
        {
            return;
        }

        DeleteConfirmPending = true;
        StatusMessage = "确认删除该联系人？保存过的名称、备注和头像会一起清除。";
    }

    [RelayCommand]
    private void CancelDelete()
    {
        DeleteConfirmPending = false;
        StatusMessage = null;
    }

    [RelayCommand]
    private async Task ConfirmDeleteAsync()
    {
        if (IsBusy || IsNew || string.IsNullOrWhiteSpace(EditorEmail))
        {
            return;
        }

        IsBusy = true;
        try
        {
            await _delete(EditorEmail.Trim());
            _preferredEmail = null;
            await _changed();
            await LoadAsync();
            if (Items.Count > 0)
            {
                _suppressSelection = true;
                SelectedItem = Items[0];
                _suppressSelection = false;
                LoadEditor(Items[0]);
            }
            else
            {
                NewContact();
            }

            StatusMessage = "联系人已删除。";
        }
        catch (Exception exception)
        {
            StatusMessage = $"删除失败：{exception.Message}";
        }
        finally
        {
            DeleteConfirmPending = false;
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void Close() => _close();

    [RelayCommand]
    private void CancelEdit()
    {
        DeleteConfirmPending = false;
        StatusMessage = null;
        if (Items.Count > 0)
        {
            _suppressSelection = true;
            SelectedItem = Items[0];
            _suppressSelection = false;
            LoadEditor(Items[0]);
        }
        else
        {
            NewContact();
        }
    }

    public void SetAvatarBytes(byte[] bytes)
    {
        _editorAvatarBytes = bytes;
        _avatarRemoved = false;
        SetEditorAvatar(Decode(bytes));
        StatusMessage = "已选择头像，保存后生效。";
    }

    public void ClearAvatar()
    {
        _editorAvatarBytes = null;
        _avatarRemoved = true;
        SetEditorAvatar(null);
        StatusMessage = "头像将在保存后清除。";
    }

    private void ReplaceAll(IReadOnlyList<ContactSuggestionDto> contacts)
    {
        Items.Clear();
        foreach (var item in _allItems)
        {
            item.Dispose();
        }

        _allItems.Clear();
        _allItems.AddRange(contacts
            .Where(contact => !string.IsNullOrWhiteSpace(contact.Address))
            .Select(contact => new ContactItemViewModel(contact)));

        ApplyFilter();

        var targetEmail = _preferredEmail ?? SelectedItem?.Email;
        ContactItemViewModel? target = null;
        if (!string.IsNullOrWhiteSpace(targetEmail))
        {
            target = _allItems.FirstOrDefault(item => string.Equals(item.Email, targetEmail, StringComparison.OrdinalIgnoreCase));
        }

        if (target is not null)
        {
            _suppressSelection = true;
            SelectedItem = target;
            _suppressSelection = false;
            LoadEditor(target);
            return;
        }

        if (_allItems.Count > 0)
        {
            _suppressSelection = true;
            SelectedItem = _allItems[0];
            _suppressSelection = false;
            LoadEditor(_allItems[0]);
        }
        else
        {
            NewContact();
        }
    }

    private void ApplyFilter()
    {
        Items.Clear();
        foreach (var item in _allItems.Where(item => item.Matches(SearchText)))
        {
            Items.Add(item);
        }

        OnPropertyChanged(nameof(IsItemsEmpty));
        OnPropertyChanged(nameof(EmptyTitle));
        OnPropertyChanged(nameof(EmptyHint));
    }

    private void LoadEditor(ContactItemViewModel item)
    {
        IsNew = false;
        EditorEmail = item.Email;
        EditorName = item.Contact.Name;
        EditorNote = item.Contact.Note;
        _editorAvatarBytes = null;
        _avatarRemoved = false;
        DeleteConfirmPending = false;
        SetEditorAvatar(item.Contact.IsManual && item.Contact.HasAvatar
            ? ContactAvatarStore.Load(item.Email)
            : null);
        StatusMessage = null;
        OnPropertyChanged(nameof(CanDelete));
        OnPropertyChanged(nameof(IsEmailReadOnly));
        OnPropertyChanged(nameof(EditorTitle));
    }

    private void SetEditorAvatar(Bitmap? bitmap)
    {
        var old = EditorAvatar;
        EditorAvatar = bitmap;
        old?.Dispose();
    }

    private static Bitmap? Decode(byte[]? bytes)
    {
        if (bytes is not { Length: > 0 })
        {
            return null;
        }

        try
        {
            using var stream = new MemoryStream(bytes, writable: false);
            return new Bitmap(stream);
        }
        catch
        {
            return null;
        }
    }
}