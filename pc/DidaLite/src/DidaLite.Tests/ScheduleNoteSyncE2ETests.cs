using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Text.Json;
using System.Threading.Tasks;
using DidaLite.App.Services;
using DidaLite.Core.Models;
using DidaLite.Data;
using DidaLite.Data.Sync;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Xunit;

namespace DidaLite.Tests;

/// <summary>
/// 课表备注的端到端同步：真的起一个 Kestrel，用真的 SyncClient 走一遍 HTTP，
/// 服务端一侧用真的 LocalScheduleNoteStore。中间不 mock 任何一层——
/// 「备注同步不了」这类问题从来不在单点上，全在接线处。
/// 环境变量是进程级的，所以跟 RemoteSyncTests 同一组串行执行。
/// </summary>
[Collection("remote-env")]
public sealed class ScheduleNoteSyncE2ETests : IDisposable
{
    private readonly string _dir;
    private readonly ScheduleNoteStore _pcNotes;

    public ScheduleNoteSyncE2ETests()
    {
        _dir = Path.Combine(Path.GetTempPath(), $"dida-snote-e2e-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_dir);
        _pcNotes = new ScheduleNoteStore(Path.Combine(_dir, "schedule_notes.json"));
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
        }
        catch
        {
            // SQLite 句柄可能还没全放，留着也无妨
        }
    }

    private SyncClient NewClient(string baseUrl)
    {
        var store = new LocalStore(Path.Combine(_dir, "dida.db"));
        store.Initialize();
        var client = SyncClient.Create(store);
        client.ScheduleNoteHost = _pcNotes;
        return client;
    }

    [Fact]
    public async Task Pc_note_reaches_the_server()
    {
        await using var server = await NoteServer.StartAsync(_dir);
        using var env = new EnvScope(server.BaseUrl);

        _pcNotes.SetLong("高等数学 I", "期末闭卷");
        _pcNotes.SetOnce(ScheduleNoteStore.OnceKey("2026-09-14", 1, "高等数学 I"), "带计算器");

        var stats = await NewClient(server.BaseUrl).SyncAsync();

        var stored = await server.Store.GetAllAsync(0);
        Assert.Equal(2, stored.Count);
        Assert.Equal("期末闭卷", stored.Single(n => n.Id == "long:高等数学 I").Body);
        Assert.Equal("带计算器", stored.Single(n => n.Id == "once:2026-09-14|1|高等数学 I").Body);

        // 服务端回传的 rev 要落到本地，否则每轮都会重新推一遍
        Assert.All(_pcNotes.Snapshot(), n => Assert.True(n.Rev > 0));
        Assert.Equal(0, stats.ScheduleNotesChanged);
    }

    [Fact]
    public async Task Phone_note_reaches_the_pc()
    {
        await using var server = await NoteServer.StartAsync(_dir);
        using var env = new EnvScope(server.BaseUrl);

        // 模拟手机端写了一条：直接落到服务端库
        await server.Store.ApplyAsync(0,
        [
            new ScheduleNoteItem
            {
                Id = "long:高等数学 I",
                Body = "手机写的",
                UpdatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            },
        ]);

        var stats = await NewClient(server.BaseUrl).SyncAsync();

        Assert.Equal(1, stats.ScheduleNotesChanged);
        Assert.Equal("手机写的", _pcNotes.GetLong("高等数学 I"));
    }

    [Fact]
    public async Task Pc_deletion_propagates_as_a_tombstone()
    {
        await using var server = await NoteServer.StartAsync(_dir);
        using var env = new EnvScope(server.BaseUrl);

        _pcNotes.SetLong("羽毛球", "带球拍");
        await NewClient(server.BaseUrl).SyncAsync();
        Assert.Single(await server.Store.GetAllAsync(0));

        _pcNotes.RemoveLong("羽毛球");
        await NewClient(server.BaseUrl).SyncAsync();

        var stored = (await server.Store.GetAllAsync(0)).Single();
        Assert.True(stored.Deleted);
        Assert.Equal(string.Empty, stored.Body);
    }

    [Fact]
    public async Task Pc_edit_wins_over_an_older_phone_edit()
    {
        await using var server = await NoteServer.StartAsync(_dir);
        using var env = new EnvScope(server.BaseUrl);

        // 手机端先写（更早），电脑端后写（更晚）——后写的必须留下
        await server.Store.ApplyAsync(0,
        [
            new ScheduleNoteItem { Id = "long:高等数学 I", Body = "手机写的", UpdatedAt = 1000 },
        ]);

        _pcNotes.SetLong("高等数学 I", "电脑写的");

        await NewClient(server.BaseUrl).SyncAsync();

        var stored = (await server.Store.GetAllAsync(0)).Single();
        Assert.Equal("电脑写的", stored.Body);
        Assert.Equal("电脑写的", _pcNotes.GetLong("高等数学 I"));
    }

    [Fact]
    public async Task Old_server_without_the_field_leaves_notes_untouched()
    {
        await using var server = await NoteServer.StartAsync(_dir, sendScheduleNotes: false);
        using var env = new EnvScope(server.BaseUrl);

        _pcNotes.SetLong("高等数学 I", "本地内容");

        var stats = await NewClient(server.BaseUrl).SyncAsync();

        // 老服务器不带这个字段：本地一条都不能丢，也不能报成"有更新"
        Assert.Equal(0, stats.ScheduleNotesChanged);
        Assert.Equal("本地内容", _pcNotes.GetLong("高等数学 I"));
    }

    private sealed class EnvScope : IDisposable
    {
        private readonly (string Key, string? Value)[] _saved;

        public EnvScope(string url)
        {
            _saved = Save();
            Environment.SetEnvironmentVariable(RemoteConfig.UrlKey, url);
            Environment.SetEnvironmentVariable(RemoteConfig.UserKey, "u");
            Environment.SetEnvironmentVariable(RemoteConfig.PasswordKey, "p");
        }

        private static (string, string?)[] Save() =>
        [
            (RemoteConfig.UrlKey, Environment.GetEnvironmentVariable(RemoteConfig.UrlKey)),
            (RemoteConfig.UserKey, Environment.GetEnvironmentVariable(RemoteConfig.UserKey)),
            (RemoteConfig.PasswordKey, Environment.GetEnvironmentVariable(RemoteConfig.PasswordKey)),
        ];

        public void Dispose()
        {
            foreach (var (key, value) in _saved) Environment.SetEnvironmentVariable(key, value);
        }
    }

    /// <summary>
    /// 极简同步服务器：协议与真的 SyncServer 一致，备注那一层用真的 LocalScheduleNoteStore。
    /// </summary>
    private sealed class NoteServer : IAsyncDisposable
    {
        private static readonly JsonSerializerOptions Json = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
            DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
        };

        private readonly WebApplication _app;

        private NoteServer(WebApplication app, LocalScheduleNoteStore store) => (_app, Store) = (app, store);

        public string BaseUrl { get; private set; } = string.Empty;

        public LocalScheduleNoteStore Store { get; }

        public static async Task<NoteServer> StartAsync(string dir, bool sendScheduleNotes = true)
        {
            var store = new LocalScheduleNoteStore(Path.Combine(dir, $"server-{Guid.NewGuid():N}.db"));

            var builder = WebApplication.CreateSlimBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));

            var app = builder.Build();
            var server = new NoteServer(app, store);

            app.MapPost("/login", async (HttpContext ctx) =>
            {
                using var _ = await JsonDocument.ParseAsync(ctx.Request.Body);
                await ctx.Response.WriteAsJsonAsync(new { token = "tok" }, Json);
            });

            app.MapPost("/sync", async (HttpContext ctx) =>
            {
                var request = await JsonSerializer.DeserializeAsync<SyncRequest>(ctx.Request.Body, Json)
                              ?? new SyncRequest();

                if (request.ScheduleNotes.Count > 0)
                    await store.ApplyAsync(0, request.ScheduleNotes);

                var notes = await store.GetAllAsync(0);

                await ctx.Response.WriteAsJsonAsync(new
                {
                    server_time = 0,
                    max_rev = 0,
                    accepted = Array.Empty<object>(),
                    rejected = Array.Empty<object>(),
                    tasks = Array.Empty<object>(),
                    alarms = Array.Empty<object>(),
                    notes = Array.Empty<object>(),
                    note_max_rev = 0,
                    schedule_notes = sendScheduleNotes ? notes : null,
                }, Json);
            });

            await app.StartAsync();
            server.BaseUrl = app.Urls.First();
            return server;
        }

        public async ValueTask DisposeAsync()
        {
            await _app.StopAsync();
            await _app.DisposeAsync();
        }
    }
}
