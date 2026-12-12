namespace AIUsageOverview;

internal sealed class CodexUsageProvider(Action<Action> post, Func<CodexUsageClient> clientFactory, AppTheme theme) : IUsageProvider
{
    public const string ProviderId = "codex";
    public string Id => ProviderId;
    public string Name => "Codex";
    public event Action? Changed;
    private readonly RefreshSchedule _schedule = new();
    private readonly UsageHistory _history = new();
    private readonly CancellationTokenSource _shutdown = new();
    private CodexUsageClient? _client;
    private LoginDialog? _login;
    private AppTheme _theme = theme;
    private string? _loginId;
    private DateTimeOffset? _loginStarted;
    private int _loginAttempt;
    private UsageState _state = UsageState.Initial;
    private bool _busy;
    private bool _exit;
    private bool _disposed;
    private bool _autoLoginOffered;
    private int _authFailures;
    private string _retryCause = "The allowance request through Codex did not complete.";
    private Task _operation = Task.CompletedTask;
    private Task _loginCompletion = Task.CompletedTask;

    private void Post(Action action) => post(action);
    private void Publish()
    {
        if (_state.Snapshot is null) _history.Clear();
        Changed?.Invoke();
    }

    public ProviderView View(DateTimeOffset now)
    {
        var recovery = _state.Status == ConnectionStatus.Retrying
            ? new RecoveryInfo(_retryCause, _busy, _schedule.Next == DateTimeOffset.MinValue ? null : _schedule.Next)
            : null;
        var canRefresh = !_busy && _loginId is null && _state.Status != ConnectionStatus.SigningIn;
        var view = ToView(_state, now, recovery);
        return view with
        {
            Windows = view.Windows.Select(_history.Attach).ToArray(),
            CanRefresh = canRefresh,
            CanConnect = !_busy && _state.Status != ConnectionStatus.SigningIn,
            NextRefreshAt = canRefresh && _state.Status == ConnectionStatus.Ready && _schedule.Next > now ? _schedule.Next : null
        };
    }

    public static ProviderView ToView(UsageState state, DateTimeOffset now, RecoveryInfo? recovery = null)
    {
        var windows = new List<AllowanceWindow>(2);
        if (state.Snapshot?.Primary is { } primary) windows.Add(new("primary", primary));
        if (state.Snapshot?.Secondary is { } secondary) windows.Add(new("secondary", secondary));
        var status = state.Status switch
        {
            ConnectionStatus.MissingCodex => ProviderStatus.Missing,
            ConnectionStatus.NeedsLogin => ProviderStatus.NeedsLogin,
            ConnectionStatus.SigningIn => ProviderStatus.SigningIn,
            ConnectionStatus.LoginFailed => ProviderStatus.LoginFailed,
            ConnectionStatus.Ready => ProviderStatus.Ready,
            ConnectionStatus.Retrying => ProviderStatus.Retrying,
            _ => ProviderStatus.Connecting
        };
        return new("Codex", status, state.StatusText(now), windows, "primary", state.IsStale(now),
            recovery is null ? null : new(recovery.Cause, recovery.Action, recovery.Details), status == ProviderStatus.SigningIn ? "Signing in…" : "Connect ChatGPT",
            status != ProviderStatus.SigningIn, status != ProviderStatus.SigningIn, state.UpdatedAt);
    }

    public void Refresh() => StartRefresh(onDemand: true);
    public void TestConnection() => StartRefresh(onDemand: true, allowSignInPrompt: false);
    public void Connect() => StartLogin();
    public void UpdateTheme(AppTheme theme)
    {
        _theme = theme;
        _login?.UpdateTheme(theme);
    }

    public void Tick(DateTimeOffset now)
    {
        if (_exit) return;
        if (_loginStarted is { } began && now - began > TimeSpan.FromMinutes(5))
        {
            _login?.SetFailure();
            _operation = CancelLoginAsync();
        }
        if (_schedule.Due && _state.Status is not (ConnectionStatus.NeedsLogin or ConnectionStatus.SigningIn or ConnectionStatus.LoginFailed))
            StartRefresh();
    }

    public void Resume()
    {
        if (_exit || _state.Status is ConnectionStatus.NeedsLogin or ConnectionStatus.SigningIn or ConnectionStatus.LoginFailed) return;
        _retryCause = "Windows resumed. The allowance reading needs to be checked again.";
        _schedule.Now();
        _state = _state with { Status = ConnectionStatus.Retrying };
        Publish();
        StartRefresh();
    }

    private CodexUsageClient Client()
    {
        if (_client is not null) return _client;
        var client = clientFactory();
        _client = client;
        client.UsageUpdated += read => Post(() =>
        {
            if (!ReferenceEquals(client, _client) || read.AccountGeneration != client.AccountGeneration || read.ConnectionGeneration != client.ConnectionGeneration || _loginId is not null) return;
            var snapshot = read.Update.Apply(_state.Snapshot, read.Full);
            if (!read.Full) _schedule.Changed(snapshot);
            var at = DateTimeOffset.UtcNow;
            if (snapshot.Plan != _state.Snapshot?.Plan) _history.Clear();
            if (read.Full || read.Update.HasPrimary) _history.Observe("primary", snapshot.Primary, at);
            if (read.Full || read.Update.HasSecondary) _history.Observe("secondary", snapshot.Secondary, at);
            _state = new(snapshot, ConnectionStatus.Ready, at);
            Publish();
        });
        client.AccountChanged += generation => Post(() =>
        {
            if (!ReferenceEquals(client, _client) || generation != client.AccountGeneration) return;
            _state = new(null, _loginId is null ? ConnectionStatus.Connecting : ConnectionStatus.SigningIn, null);
            _schedule.Now(); Publish();
        });
        client.Disconnected += generation => Post(() =>
        {
            if (!ReferenceEquals(client, _client) || generation != client.ConnectionGeneration) return;
            if (_loginId is not null || _state.Status is ConnectionStatus.NeedsLogin or ConnectionStatus.SigningIn or ConnectionStatus.LoginFailed) return;
            _retryCause = "The local Codex app-server connection closed.";
            _state = _state with { Status = ConnectionStatus.Retrying };
            if (!_busy) _schedule.Failed();
            Publish();
        });
        return client;
    }
    private void StartRefresh(bool onDemand = false, bool allowSignInPrompt = true)
    { if (!_busy && !_exit && _loginId is null) _operation = RefreshAsync(onDemand, allowSignInPrompt); }
    private async Task RefreshAsync(bool onDemand, bool allowSignInPrompt)
    {
        _busy = true; Publish();
        var offerLogin = false;
        var client = Client();
        try
        {
            var read = await client.ReadRateLimitsAsync(_shutdown.Token);
            if (_exit || !ReferenceEquals(client, _client) || read.AccountGeneration != client.AccountGeneration || read.ConnectionGeneration != client.ConnectionGeneration) return;
            if (!client.Connected) throw new IOException("Codex disconnected.");
            _authFailures = 0;
            _schedule.Succeeded(read.Update.Apply(_state.Snapshot, true), onDemand);
        }
        catch (OperationCanceledException) when (_shutdown.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (_exit) return;
            Diagnostics.Write("usage-refresh", error);
            _retryCause = RecoveryInfo.CauseFor(error);
            _schedule.Failed();
            if (error is RpcFailure { NeedsLogin: true } && ++_authFailures >= 2)
            {
                _state = new(null, ConnectionStatus.NeedsLogin, null);
                offerLogin = allowSignInPrompt && !_autoLoginOffered;
                if (offerLogin) _autoLoginOffered = true;
            }
            else
            {
                if (error is not RpcFailure { NeedsLogin: true }) _authFailures = 0;
                _state = _state with { Status = error is System.ComponentModel.Win32Exception { NativeErrorCode: 2 } ? ConnectionStatus.MissingCodex : ConnectionStatus.Retrying };
            }
        }
        finally { _busy = false; if (!_exit) Publish(); }
        if (offerLogin) Post(StartLogin);
    }
    private void StartLogin()
    {
        if (_busy || _exit) return;
        if (_loginId is not null) { _login?.Activate(); return; }
        _operation = LoginAsync();
    }
    private async Task LoginAsync()
    {
        var attempt = ++_loginAttempt;
        _busy = true; _autoLoginOffered = true;
        _state = new(null, ConnectionStatus.SigningIn, null); Publish();
        try
        {
            if (_login is null)
            {
                var dialog = new LoginDialog(_theme); _login = dialog;
                dialog.RetryRequested += StartLogin;
                dialog.FormClosed += (_, _) =>
                {
                    if (!ReferenceEquals(_login, dialog)) return;
                    _login = null;
                    if (!_exit && (_loginId is not null || _busy)) _operation = CancelLoginAsync();
                };
            }
            _login.SetPending(); _login.Show();
            var client = Client();
            var login = await client.StartLoginAsync(_shutdown.Token);
            if (_exit || attempt != _loginAttempt) return;
            _loginId = login.Id; _loginStarted = DateTimeOffset.UtcNow;
            if (!login.Completion.IsCompleted) _login.SetLogin(login.Url);
            _loginCompletion = ObserveLoginAsync(client, login);
        }
        catch (OperationCanceledException) when (_shutdown.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (_exit || attempt != _loginAttempt) return;
            Diagnostics.Write("login-start", error);
            _loginId = null; _loginStarted = null;
            _state = new(null, error is System.ComponentModel.Win32Exception { NativeErrorCode: 2 } ? ConnectionStatus.MissingCodex : ConnectionStatus.LoginFailed, null);
            _login?.SetFailure();
        }
        finally { if (attempt == _loginAttempt) _busy = false; if (!_exit) Publish(); }
    }
    private async Task ObserveLoginAsync(CodexUsageClient client, LoginStart login)
    {
        var success = false;
        try { success = await login.Completion; }
        catch (OperationCanceledException) { }
        if (_exit || !ReferenceEquals(client, _client) || _loginId != login.Id) return;
        _loginId = null; _loginStarted = null;
        if (success)
        {
            _authFailures = 0;
            _state = UsageState.Initial;
            var dialog = _login; _login = null; dialog?.Close(); dialog?.Dispose();
            _schedule.Now();
        }
        else
        {
            _state = UsageState.Initial with { Status = ConnectionStatus.LoginFailed };
            _login?.SetFailure(); _login?.Show();
        }
        Publish();
    }
    private async Task CancelLoginAsync()
    {
        ++_loginAttempt;
        _busy = true; _loginId = null; _loginStarted = null;
        var client = _client; _client = null;
        try { if (client is not null) await client.DisposeAsync(); }
        finally { _busy = false; _state = new(null, ConnectionStatus.NeedsLogin, null); if (!_exit) Publish(); }
    }

    public void Abort()
    {
        if (_exit) return;
        _exit = true;
        _shutdown.Cancel();
        _login?.Close();
        _client?.Abort();
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        Abort();
        var client = _client;
        _client = null;
        try
        {
            if (client is not null) await client.DisposeAsync();
            await _operation;
            await _loginCompletion;
        }
        catch (Exception error) { Diagnostics.Write("codex-shutdown", error); }
        finally
        {
            _login?.Dispose();
            _shutdown.Dispose();
        }
    }
}
