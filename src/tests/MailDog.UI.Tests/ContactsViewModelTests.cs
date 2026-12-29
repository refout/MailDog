using MailDog.Contracts.Dto;
using MailDog.Contracts.Messages;
using MailDog.UI.ViewModels;

namespace MailDog.UI.Tests;

public sealed class ContactsViewModelTests
{
    [Fact]
    public async Task SaveAndDeleteFlowUpdatesContactList()
    {
        var contacts = new List<ContactSuggestionDto>
        {
            new() { Address = "alice@example.com", Name = "Alice", LastSeen = DateTimeOffset.UtcNow }
        };
        SaveContactRequest? saved = null;
        string? deleted = null;
        var changedCount = 0;

        var vm = new ContactsViewModel(
            () => Task.FromResult<IReadOnlyList<ContactSuggestionDto>>(contacts.ToArray()),
            request =>
            {
                saved = request;
                contacts.RemoveAll(item => string.Equals(item.Address, request.Email, StringComparison.OrdinalIgnoreCase));
                contacts.Add(new ContactSuggestionDto
                {
                    Address = request.Email,
                    Name = request.Name,
                    Note = request.Note,
                    IsManual = true,
                    LastSeen = DateTimeOffset.UtcNow
                });
                return Task.CompletedTask;
            },
            email =>
            {
                deleted = email;
                contacts.RemoveAll(item => string.Equals(item.Address, email, StringComparison.OrdinalIgnoreCase));
                return Task.CompletedTask;
            },
            () =>
            {
                changedCount++;
                return Task.CompletedTask;
            },
            () => { });

        await vm.LoadAsync();
        var item = Assert.Single(vm.Items);
        vm.SelectedItem = item;
        Assert.Equal("alice@example.com", vm.EditorEmail);

        vm.EditorName = "Alice Chen";
        vm.EditorNote = "客户";
        await vm.SaveCommand.ExecuteAsync(null);

        Assert.NotNull(saved);
        Assert.Equal("alice@example.com", saved!.Email);
        Assert.Equal("Alice Chen", saved.Name);
        Assert.Equal("客户", saved.Note);
        Assert.Equal(1, changedCount);
        Assert.Equal("Alice Chen", Assert.Single(vm.Items).DisplayName);
        Assert.Equal("联系人已保存。", vm.StatusMessage);

        vm.RequestDeleteCommand.Execute(null);
        Assert.Null(deleted);
        Assert.True(vm.DeleteConfirmPending);

        await vm.ConfirmDeleteCommand.ExecuteAsync(null);
        Assert.Equal("alice@example.com", deleted);
        Assert.Equal(2, changedCount);
        Assert.Empty(vm.Items);
        Assert.True(vm.IsNew);
        Assert.Equal("联系人已删除。", vm.StatusMessage);
    }
}