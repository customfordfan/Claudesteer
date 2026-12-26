// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.Track;
using AgOpenWeb.RemoteServer;
using AgOpenWeb.RemoteWiring;
using AgOpenWeb.Services;
using AgOpenWeb.Services.Interfaces;
using AgOpenWeb.ViewModels.SureTrack;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace AgOpenWeb.ViewModels.Tests;

/// <summary>
/// The Auto Track button while the SureTrack passes steer: refused, and the operator told why (fork only,
/// <see cref="SureTrackController.RefusesAutoTrack"/>). Pressed as a screen presses it, through the command handler the
/// wiring registers, on the backend the heads build.
/// </summary>
[TestFixture, NonParallelizable] // the backend's state lease sets the statics (ConfigurationStore.Instance)
public class SureTrackAutoTrackTests
{
    private const string Refusal = "Not available while \"Guide With SureTrack\" is active";

    private string _dataRoot = null!;
    private string? _dataRootBefore;
    private ServiceProvider _sp = null!;
    private IUiDispatcher _host = null!;
    private MainViewModel _vm = null!;
    private Action<string, string> _handler = null!;
    private readonly List<string> _told = new();
    private Track _line = null!;

    [SetUp]
    public void SetUp()
    {
        _dataRootBefore = Environment.GetEnvironmentVariable(AppDataRoot.EnvVar);
        _dataRoot = Path.Combine(Path.GetTempPath(), "aow-stauto-" + Guid.NewGuid().ToString("N"));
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
            _line = new Track { Name = "AB", Type = TrackType.ABLine, Points = new List<Vec3> { new(20, 0, 0), new(20, 100, 0) } };
            _vm.SavedTracks.Add(_line);
            for (int i = 0; i < 4; i++)
                _vm.SavedTracks.Add(Track.FromRow($"Row {i + 1}", new List<Vec3> { new(i, 0, 0), new(i, 50, 0), new(i, 100, 0) }));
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

    private void OnHost(Action a) => Assert.That(_host.InvokeAsync(a).Wait(TimeSpan.FromSeconds(10)), Is.True, "the host loop answers");

    private void Press(string cmd)
    {
        _handler(cmd, "");
        OnHost(() => { }); // what the press posted has run
    }

    [Test]
    public void While_the_passes_steer_a_press_is_refused_and_told()
    {
        Press("suretrack.guideEnable");
        Assert.That(_sp.GetRequiredService<SureTrackController>().OwnsSteering, Is.True, "guiding");
        Press("track.autoTrack");
        Assert.Multiple(() =>
        {
            Assert.That(_told, Is.EqualTo(new[] { Refusal }));
            Assert.That(_vm.IsAutoTrackEnabled, Is.False);
        });
    }

    [Test]
    public void Without_them_it_goes_on_as_always()
    {
        Press("track.autoTrack");
        Assert.That(_vm.IsAutoTrackEnabled, Is.True);
        Press("track.autoTrack");
        Press("suretrack.guideEnable");
        OnHost(() => _vm.SelectedTrack = _line); // another line chosen over the passes
        Press("track.autoTrack");
        Assert.Multiple(() =>
        {
            Assert.That(_vm.IsAutoTrackEnabled, Is.True, "the operator's own line steers, not the passes");
            Assert.That(_told, Is.Empty);
        });
    }
}
