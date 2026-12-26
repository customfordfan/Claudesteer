// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models.Configuration;
using AgOpenWeb.RemoteServer;
using AgOpenWeb.RemoteWiring;
using AgOpenWeb.Services;
using AgOpenWeb.Services.Interfaces;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace AgOpenWeb.ViewModels.Tests;

/// <summary>
/// An open field on the backend the heads build, its commands sent as a screen sends them, through the handler the
/// wiring registers: for the tests of SureTrack's commands.
/// </summary>
public abstract class SureTrackOnBackend
{
    private string _dataRoot = null!;
    private string? _dataRootBefore;
    protected ServiceProvider _sp = null!;
    private IUiDispatcher _host = null!;
    protected MainViewModel _vm = null!;
    private Action<string, string> _handler = null!;
    protected readonly List<string> _told = new();

    /// <summary>The field's tracks, on the host loop with the field open.</summary>
    protected abstract void AddTracks();

    [SetUp]
    public void SetUp()
    {
        _dataRootBefore = Environment.GetEnvironmentVariable(AppDataRoot.EnvVar);
        _dataRoot = Path.Combine(Path.GetTempPath(), "aow-st-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dataRoot);
        Environment.SetEnvironmentVariable(AppDataRoot.EnvVar, _dataRoot); // not the developer's own settings

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddBackendServices();
        // What each head registers of its own.
        services.AddSingleton<ILocalNetworkInfoProvider, SystemLocalNetworkInfoProvider>();
        services.AddSingleton<AgOpenWeb.Services.Network.INetworkWatcher, AgOpenWeb.Services.Network.NetworkWatcher>();
        services.AddSingleton<IBatteryService, AgOpenWeb.Services.Battery.NullBatteryService>();
        _sp = services.BuildServiceProvider();
        _sp.GetRequiredService<ISettingsService>().Load();
        _sp.GetRequiredService<IConfigurationService>().LoadAppSettings();
        _sp.GetRequiredService<IPersistentStateService>().Load();
        WebBackend.WireCrossServices(_sp);

        _host = _sp.GetRequiredService<IUiDispatcher>();
        var server = new RemoteServerHost();
        _told.Clear();
        OnHost(() =>
        {
            _vm = _sp.GetRequiredService<MainViewModel>();
            RemoteServerWiring.Wire(server, _vm, _sp, _sp.GetRequiredService<IConfigurationService>(),
                Substitute.For<IBoundaryImageryCapture>());
            _vm.FailureReported += _told.Add;
            _vm.State.Field.ActiveField = new Models.Field { Name = "Home" };
            _vm.IsFieldOpen = true;
            AddTracks();
        });
        _handler = (Action<string, string>)typeof(RemoteServerHost)
            .GetField("_commandHandler", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .GetValue(server)!;
    }

    [TearDown]
    public void TearDown()
    {
        BugReportRemote.Stop();
        AgShareRemote.Ui = null;
        _sp.Dispose();
        Environment.SetEnvironmentVariable(AppDataRoot.EnvVar, _dataRootBefore);
        try { Directory.Delete(_dataRoot, true); } catch { }
        ConfigurationStore.SetInstance(new ConfigurationStore());
    }

    protected void OnHost(Action a) => Assert.That(_host.InvokeAsync(a).Wait(TimeSpan.FromSeconds(10)), Is.True, "the host loop answers");

    protected void Press(string cmd, string arg = "")
    {
        _handler(cmd, arg);
        OnHost(() => { }); // what the press posted has run
    }
}
