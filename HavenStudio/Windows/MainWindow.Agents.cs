using System;
using System.ComponentModel;
using System.IO;
using System.Net.Sockets;
using HavenStudio.Mcp;

namespace HavenStudio.Windows;

/// <summary>AI agents that work in this window.</summary>
public partial class MainWindow
{
    private WindowHost? _agentHost;

    private void StartAgentAccess()
    {
        SettingsStore.Current.PropertyChanged += OnAgentSettingChanged;
        _viewModel.Agents.PropertyChanged += OnAgentsChanged;
        Activated += OnActivatedForAgents;
        UpdateAgentAccess();
    }

    private void StopAgentAccess()
    {
        SettingsStore.Current.PropertyChanged -= OnAgentSettingChanged;
        _viewModel.Agents.PropertyChanged -= OnAgentsChanged;
        Activated -= OnActivatedForAgents;
        _agentHost?.Dispose();
        _agentHost = null;
    }

    private void OnAgentSettingChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SettingsStore.LetAgentsUseWindow))
        {
            UpdateAgentAccess();
        }
    }

    private void UpdateAgentAccess()
    {
        if (!SettingsStore.Current.LetAgentsUseWindow)
        {
            _agentHost?.Dispose();
            _agentHost = null;
            return;
        }
        try
        {
            _agentHost ??= WindowHost.Start(_viewModel);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or SocketException or ArgumentException)
        {
            // Haven itself works without it.
            _log.Error(exception, "Agents cannot connect to this window");
        }
    }

    private void OnActivatedForAgents(object? sender, EventArgs e) => _agentHost?.MarkAsUsed();

    /// <summary>What the user does while an agent changes the map would end up in the edit of the agent.</summary>
    private void OnAgentsChanged(object? sender, PropertyChangedEventArgs e)
    {
        Shell.IsHitTestVisible = !_viewModel.Agents.IsEditing;
        if (_viewModel.Agents.IsEditing)
        {
            // It is in a popup, which still gets clicks and keys.
            HideStageSelector();
        }
    }
}
