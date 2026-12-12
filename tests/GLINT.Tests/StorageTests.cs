using System.Text;
using GLINT.Core.AI;
using GLINT.Core.Conversations;
using GLINT.Core.Settings;
using GLINT.Infrastructure.Configuration;
using GLINT.Infrastructure.Database;
using GLINT.Infrastructure.Security;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace GLINT.Tests;

public sealed class StorageTests : IDisposable
{
    private readonly TempDir _dir = new();
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    public void Dispose() => _dir.Dispose();

    [Fact]
    public async Task Conversations_are_listed_by_recent_activity()
    {
        var time = new FakeTimeProvider(DateTimeOffset.UnixEpoch);
        var store = Db.Store(_dir, time);
        var a = await store.CreateAsync("A", Ct);
        time.Advance(TimeSpan.FromSeconds(1));
        var b = await store.CreateAsync("B", Ct);
        time.Advance(TimeSpan.FromSeconds(1));
        await store.AppendMessageAsync(a.Id, ChatRole.User, "bump", MessageStatus.Complete, Ct);

        Assert.Equal([a.Id, b.Id], (await store.ListAsync(10, Ct)).Select(c => c.Id));
        Assert.Single(await store.ListAsync(1, Ct));
    }

    [Fact]
    public async Task Messages_return_newest_window_in_chronological_order()
    {
        var store = Db.Store(_dir);
        var c = await store.CreateAsync("t", Ct);
        for (var i = 0; i < 5; i++)
            await store.AppendMessageAsync(c.Id, i % 2 == 0 ? ChatRole.User : ChatRole.Assistant, $"m{i}", MessageStatus.Complete, Ct);

        var window = await store.GetMessagesAsync(c.Id, 3, Ct);
        Assert.Equal(["m2", "m3", "m4"], window.Select(m => m.Text));
        Assert.True(window[0].Id < window[1].Id);
    }

    [Fact]
    public async Task Delete_cascades_and_rename_persists()
    {
        var store = Db.Store(_dir);
        var c = await store.CreateAsync("old", Ct);
        await store.AppendMessageAsync(c.Id, ChatRole.User, "x", MessageStatus.Complete, Ct);
        await store.RenameAsync(c.Id, "new", Ct);
        Assert.Equal("new", (await store.ListAsync(10, Ct)).Single().Title);

        await store.DeleteAsync(c.Id, Ct);
        Assert.Empty(await store.ListAsync(10, Ct));
        Assert.Empty(await store.GetMessagesAsync(c.Id, 10, Ct));
    }

    [Fact]
    public async Task Appending_to_unknown_conversation_fails()
    {
        var store = Db.Store(_dir);
        await Assert.ThrowsAnyAsync<Exception>(() => store.AppendMessageAsync(Guid.NewGuid(), ChatRole.User, "x", MessageStatus.Complete, Ct));
    }

    [Fact]
    public async Task Database_reopens_without_re_migrating()
    {
        var c = await Db.Store(_dir).CreateAsync("persist", Ct);
        var reopened = new SqliteConversationStore(new SqliteDatabase(_dir.File("glint.db")), TimeProvider.System);
        Assert.Equal(c.Id, (await reopened.ListAsync(10, Ct)).Single().Id);
    }

    [Fact]
    public async Task Settings_round_trip_and_are_normalised()
    {
        var path = _dir.File("settings.json");
        using (var store = new JsonSettingsStore(path, NullLogger<JsonSettingsStore>.Instance))
            await store.SaveAsync(new GlintSettings { Model = "  m1 ", Temperature = 9, UserName = "  Mayank " }, Ct);

        using var reloaded = new JsonSettingsStore(path, NullLogger<JsonSettingsStore>.Instance);
        Assert.Equal(("m1", 2.0, "Mayank"), (reloaded.Current.Model, reloaded.Current.Temperature, reloaded.Current.UserName));
    }

    [Fact]
    public void Settings_missing_from_an_older_file_keep_their_defaults()
    {
        // Seen live: a file from before AllowControl existed loaded it as false, so GLINT said "opening Chrome" and didn't.
        var path = _dir.File("settings.json");
        File.WriteAllText(path, """{ "model": "m1", "voiceSeesScreen": false, "screenHotkey": "Ctrl+Alt+E" }""");
        using var store = new JsonSettingsStore(path, NullLogger<JsonSettingsStore>.Instance);
        Assert.Equal(("m1", false, true, true), (store.Current.Model, store.Current.VoiceSeesScreen, store.Current.AllowControl, store.Current.ShowOrb));
    }

    [Fact]
    public void Corrupt_settings_fall_back_to_defaults_and_keep_a_copy()
    {
        var path = _dir.File("settings.json");
        File.WriteAllText(path, "{ not json");
        using var store = new JsonSettingsStore(path, NullLogger<JsonSettingsStore>.Instance);
        Assert.Equal(GlintSettings.DefaultModel, store.Current.Model);
        Assert.True(File.Exists(path + ".bad"));
    }

    private sealed class XorProtector : ISecretProtector
    {
        public byte[] Protect(byte[] p) => p.Select(b => (byte)(b ^ 0x5A)).ToArray();
        public byte[] Unprotect(byte[] c) => Protect(c);
    }

    [Fact]
    public async Task Secrets_are_stored_protected_and_deletable()
    {
        var store = new ProtectedFileSecretStore(_dir.Path, new XorProtector());
        await store.SetAsync(SecretNames.GeminiApiKey, " AIza-secret ", Ct);

        Assert.Equal("AIza-secret", await store.GetAsync(SecretNames.GeminiApiKey, Ct));
        var raw = await File.ReadAllBytesAsync(Path.Combine(_dir.Path, "gemini-api-key.secret"), Ct);
        Assert.DoesNotContain("AIza", Encoding.UTF8.GetString(raw), StringComparison.Ordinal);

        await store.DeleteAsync(SecretNames.GeminiApiKey, Ct);
        Assert.Null(await store.GetAsync(SecretNames.GeminiApiKey, Ct));
    }

    [Theory]
    [InlineData("../escape")]
    [InlineData("UPPER")]
    [InlineData("")]
    public async Task Secret_names_cannot_escape_directory(string name)
        => await Assert.ThrowsAsync<ArgumentException>(() => new ProtectedFileSecretStore(_dir.Path, new XorProtector()).GetAsync(name, Ct));

    [Fact]
    public async Task Off_windows_protector_refuses_rather_than_storing_plaintext()
    {
        var store = new ProtectedFileSecretStore(_dir.Path, new UnavailableSecretProtector());
        await Assert.ThrowsAsync<PlatformNotSupportedException>(() => store.SetAsync(SecretNames.GeminiApiKey, "k", Ct));
        Assert.Empty(Directory.GetFiles(_dir.Path));
    }
}
