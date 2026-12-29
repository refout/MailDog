using CommunityToolkit.Mvvm.Input;
using MailDog.Contracts.Dto;
using MailDog.Contracts.Ipc;
using MailDog.Contracts.Messages;

namespace MailDog.UI.ViewModels;

public sealed partial class MainWindowViewModel
{
    private readonly Dictionary<string, ContactSuggestionDto> _manualContacts = new(StringComparer.OrdinalIgnoreCase);

    public ContactsViewModel Contacts { get; }

    private async Task<IReadOnlyList<ContactSuggestionDto>> FetchContactsAsync(int limit, bool savedOnly)
    {
        var response = await _engine.RequestAsync<ContactsResponse>(
            IpcMessageTypes.ListContacts,
            new ListContactsRequest { Limit = limit, SavedOnly = savedOnly });
        return response.Items;
    }

    private async Task<IReadOnlyList<ContactSuggestionDto>> LoadManagedContactsAsync()
        => await FetchContactsAsync(2000, savedOnly: true);

    private async Task SaveContactAsync(SaveContactRequest request)
    {
        await _engine.RequestAsync<OkResponse>(IpcMessageTypes.SaveContact, request);
    }

    private async Task DeleteContactAsync(string email)
    {
        await _engine.RequestAsync<OkResponse>(
            IpcMessageTypes.DeleteContact,
            new DeleteContactRequest { Email = email });
    }

    private async Task OnContactsChangedAsync()
    {
        await LoadContactsAsync();
    }

    [RelayCommand]
    private async Task OpenContactsAsync()
    {
        IsSettingsOpen = false;
        IsContactsOpen = true;
        await Contacts.LoadAsync();
    }

    [RelayCommand]
    private async Task EditReaderContactAsync()
    {
        var email = _currentBody?.FromAddress;
        if (string.IsNullOrWhiteSpace(email))
        {
            email = SelectedMessage?.SenderAddress;
        }

        if (string.IsNullOrWhiteSpace(email))
        {
            return;
        }

        IsSettingsOpen = false;
        IsContactsOpen = true;
        await Contacts.OpenForEmailAsync(email, _currentBody?.FromName ?? SelectedMessage?.SenderName);
    }

    private void CloseContacts()
    {
        IsContactsOpen = false;
        RefreshReaderAppearance();
    }

    private void RebuildManualContactMap()
    {
        _manualContacts.Clear();
        foreach (var contact in _contacts)
        {
            if (contact.IsManual && !string.IsNullOrWhiteSpace(contact.Address))
            {
                _manualContacts[contact.Address.Trim()] = contact;
            }
        }
    }

    private ContactSuggestionDto? FindManualContact(string? address)
    {
        if (string.IsNullOrWhiteSpace(address))
        {
            return null;
        }

        return _manualContacts.GetValueOrDefault(address.Trim());
    }

    private void ApplyContactOverrides()
    {
        foreach (var message in _allMessages.Concat(_searchExtraMessages))
        {
            message.ApplyContact(FindManualContact(message.SenderAddress));
        }

        if (SelectedMessage is { } selected
            && _currentBody?.MessageId == selected.Id)
        {
            Reader.SenderName = selected.Sender;
            Reader.SenderAddress = selected.SecondarySenderAddress;
            Reader.AvatarInitial = selected.AvatarInitial;
            Reader.AvatarBrush = selected.AvatarBrush;
            Reader.AvatarImage = selected.AvatarImage;
        }

        ScheduleStartupSnapshotSave();
    }
}