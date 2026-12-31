#if PUBLIC_BETA
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using System.Security.Cryptography;
using static AETHER.Ui;
[assembly: System.Runtime.InteropServices.DefaultDllImportSearchPaths(System.Runtime.InteropServices.DllImportSearchPath.System32)]
namespace AETHER;

public sealed partial class MainWindow
{
    bool startupPending, applyingUpdate, installAtExit, updateReady, canResume;
    UpdateOffer? offered;
    CancellationTokenSource? transfer;
    Action? refreshUpdate;
    string updateState = "";
    (long Done, long Total, double Rate) metrics;

    async Task<bool> ConfirmStartupAsync()
    {
        startupPending = true;
        try
        {
            // The profile is open and the compiled XAML has rendered. A failed
            // handshake must close this process before the helper restores it.
            if (await Task.Run(UpdateApply.Acknowledge))
            {
                Diagnosis.Note(DiagnosticKind.UpdateInstalled);
                Notice("AETHER", BuildNumber.Current.Label + "  ·  " + L("Update installiert.", "Update installed."));
            }
            _ = CleanupUpdatesAsync(life.Token);
            return !closing;
        }
        catch (Exception ex) when (Fault.Recoverable(ex))
        {
            Diagnosis.Note(DiagnosticKind.UpdateFailed, ex);
            Program.Failure(ex);
            await Shutdown();
            return false;
        }
        finally { startupPending = false; }
    }

    static async Task CleanupUpdatesAsync(CancellationToken token)
    {
        try
        {
            // The helper may still hold its image when the first startup
            // receipt arrives. Wait until it can release the authenticated tree.
            await Task.Delay(TimeSpan.FromSeconds(15), token).ConfigureAwait(false);
            await Task.Run(UpdateApply.Cleanup, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    async void StartUpdateChecks()
    {
        if (studio || closing) return;
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(5), life.Token);
            while (!closing)
            {
                if (cfg.AutoUpdates) await CheckUpdatesAsync(false);
                await Task.Delay(TimeSpan.FromHours(6), life.Token);
            }
        }
        catch (OperationCanceledException) when (life.IsCancellationRequested) { }
        catch (Exception ex) when (Fault.Recoverable(ex)) { Diagnosis.Note(DiagnosticKind.UpdateFailed, ex); }
    }

    bool RecordingBusy => capture != null || startingCapture || !recordingChange.IsCompleted || PlannerBusy;
    bool CanUpdate => !studio && !closing && !startupPending && !RecordingBusy && !dialogActive &&
        current == null && tiles.Count == 0 && !slot.Opening && !retiring.Any(t => !t.IsCompleted) &&
        welcome?.ImportBusy != true && !ListingsBusy;

    async Task RequestCloseAsync()
    {
        if (applyingUpdate || startupPending || closing || profileBusy) return;
        if (installAtExit && updateReady && transfer == null && CanUpdate)
            await InstallUpdateAsync(true);
        if (!closing) await Shutdown();
    }

    void ShowUpdates()
    {
        var page = Page19();
        page.Children.Add(Hint17(BuildNumber.Current.Label == "1.0.0-beta.1" ? "AETHER BETA 1.0" : "AETHER  " + BuildNumber.Current.Label, true));
        page.Children.Add(Hint17(BuildNumber.Current.Label));
        page.Children.Add(Hint17((Preview.Portable ? "Portable" : L("Installiert","Installed")) + "  ·  Windows x64"));
        if (studio)
        {
            page.Children.Add(Hint17(L("Wechsle für Updates zurück zu deiner Bibliothek.",
                "Return to your library to manage updates.")));
            OpenRail(L("Version und Updates","Version and updates"), page, "updates", 470);
            return;
        }

        var channel = Id17(new ComboBox { Header = T("updateChannel"), HorizontalAlignment = HorizontalAlignment.Stretch },
            "updates.channel", T("updateChannel"));
        channel.Items.Add(T("stableChannel"));
        channel.Items.Add(T("betaChannel"));
        channel.SelectedIndex = cfg.BetaUpdates ? 1 : 0;
        var automatic = Id17(new ToggleSwitch { Header = T("autoUpdates"), IsOn = cfg.AutoUpdates },
            "updates.auto", T("autoUpdates"));
        page.Children.Add(channel);
        page.Children.Add(automatic);
        page.Children.Add(Hint17(T("uxUpdateStatus"), true));
        var target = Hint17("");
        var status = Id17(Hint17(""), "updates.status", T("uxUpdateStatus"));
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        var track = Id17(new ProgressBar { Minimum = 0, Maximum = 1 }, "updates.progress", T("downloading"));
        var detail = Hint17("");
        var checkedAt = Hint17("");
        var hint = Hint17("");
        foreach (var element in new FrameworkElement[] { target, status, track, detail, checkedAt, hint })
            page.Children.Add(element);

        Button Command(string name, Action action, bool primary = false)
        {
            var label = T(name);
            var button = Id17(new Button { Content = label, HorizontalAlignment = HorizontalAlignment.Stretch },
                "updates." + name, label);
            if (primary) button.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
            button.Click += (_, _) => action();
            page.Children.Add(button);
            return button;
        }

        var get = Command("download", () => _ = DownloadUpdateAsync(false), true);
        var resume = Command("uxResumeTransfer", () => _ = DownloadUpdateAsync(false), true);
        var abort = Command("cancel", () => transfer?.Cancel());
        var restart = Command("upgradeNow", () => _ = InstallUpdateAsync(false), true);
        var later = Command("upgradeLater", () => Schedule(true));
        var defer = Command("upgradeCancel", () => Schedule(false));
        var check = Command("checkUpdate", () => _ = CheckUpdatesAsync(true));
        var changes = Id17(Hint17(L("Was ist neu?", "What’s new?"), true), "updates.changes", L("Änderungen", "Release notes"));
        var notes = Id17(new TextBlock { TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true },
            "updates.notes", L("Änderungen", "Release notes"));
        page.Children.Add(changes);
        page.Children.Add(notes);
        page.Children.Add(Hint17(T("downloadHint")));
        page.Children.Add(Hint17(T("betaSignature")));

        static void Visible(FrameworkElement element, bool show) =>
            element.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        void Render()
        {
            bool idle = transfer == null && !applyingUpdate;
            bool available = offered != null && !updateReady && idle;
            bool ready = updateReady && idle;
            automatic.IsEnabled = channel.IsEnabled = idle;
            target.Text = offered == null ? "" : T("updateAvailable") + "  ·  " + offered.Item.Label;
            Visible(target, offered != null);
            // Show only the signed plain-text notes. The GitHub description is not trusted.
            var description = offered?.Item.Notes.Trim() ?? "";
            if (notes.Text != description) notes.Text = description;
            Visible(changes, description.Length > 0);
            Visible(notes, description.Length > 0);
            status.Text = updateState.Length > 0 ? updateState : T("uxUpdateCheckHint");
            if (ready && installAtExit && updateState == T("verified")) status.Text = T("upgradeScheduled");
            checkedAt.Text = cfg.Checked > 0 && cfg.Checked < 253402300800 ?
                L("Zuletzt geprüft am ", "Last checked ") + DateTimeOffset.FromUnixTimeSeconds(cfg.Checked).ToLocalTime().ToString("g") : "";
            Visible(checkedAt, checkedAt.Text.Length != 0);
            Visible(track, !idle);
            track.IsIndeterminate = !idle && metrics.Total <= 0;
            Visible(detail, !idle && metrics.Total > 0);
            if (metrics.Total > 0)
            {
                track.Value = (double)metrics.Done / metrics.Total;
                detail.Text = $"{track.Value:P0}  ·  {metrics.Done/1048576d:N1} / {metrics.Total/1048576d:N1} MiB" +
                    (metrics.Rate > 0 ? $"  ·  {metrics.Rate/1048576d:N1} MiB/s" : "");
            }
            hint.Text = ready && !CanUpdate ? T(RecordingBusy ? "uxUpdateRecording" : "updateBusy") :
                available && canResume ? T("uxResumeHint") : "";
            Visible(hint, hint.Text.Length != 0);
            Visible(check, idle);
            Visible(get, available && !canResume);
            Visible(resume, available && canResume);
            Visible(abort, transfer != null);
            Visible(restart, ready);
            restart.IsEnabled = ready && CanUpdate;
            Visible(later, ready && !installAtExit);
            Visible(defer, ready && installAtExit);
        }

        void Schedule(bool value)
        {
            installAtExit = value;
            cfg.DeferredPackage = value ? "" : offered?.Item.Digest ?? "";
            db.Save(cfg);
            refreshUpdate?.Invoke();
        }
        channel.SelectionChanged += (_, _) =>
        {
            if (channel.SelectedIndex < 0 || !channel.IsEnabled) return;
            cfg.BetaUpdates = channel.SelectedIndex == 1;
            db.Save(cfg);
            offered = null;
            updateReady = installAtExit = canResume = false;
            updateState = "";
            Render();
            if (cfg.AutoUpdates) _ = CheckUpdatesAsync(false);
        };
        automatic.Toggled += (_, _) =>
        {
            cfg.AutoUpdates = automatic.IsOn;
            if (!cfg.AutoUpdates) installAtExit = false;
            db.Save(cfg);
            Render();
            if (cfg.AutoUpdates) _ = CheckUpdatesAsync(false);
        };
        var clock = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        clock.Tick += (_, _) => { if (!closing && railOpen && panelId == "updates") Render(); };
        page.Loaded += (_, _) => { refreshUpdate = Render; Render(); clock.Start(); };
        page.Unloaded += (_, _) => { clock.Stop(); if (refreshUpdate == Render) refreshUpdate = null; };
        Render();
        OpenRail(L("Version und Updates","Version and updates"), page, "updates", 470);
    }

    Task<byte[]> FetchUpdate(string url, int limit, CancellationToken token) =>
        network.Fetch(url, null, token, limit, github: true);

    async Task CheckUpdatesAsync(bool manual)
    {
        if (studio || closing || transfer != null || applyingUpdate || profileBusy) return;
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(life.Token);
        cancel.CancelAfter(TimeSpan.FromMinutes(2));
        transfer = cancel;
        metrics = default;
        updateState = L("Suche nach Updates …", "Checking for updates…");
        refreshUpdate?.Invoke();
        try
        {
            if (!SignedRelease.Configured) throw new Fault("publisherMissing");
            var found = await UpdateFeed.Discover(db, cfg.BetaUpdates, FetchUpdate, cancel.Token);
            cancel.Token.ThrowIfCancellationRequested();
            if (found?.Item.Digest != offered?.Item.Digest) updateReady = installAtExit = false;
            offered = found;
            canResume = found != null && db.PendingDownload()?.Target == UpdateStore.TargetId(found.Location, found.Item);
            cfg.Checked = Clock.Now;
            db.Save(cfg);
            updateState = T(found == null ? "current" : updateReady ? "verified" : "updateAvailable");
            if (found == null) return;
            if (!updateReady && cfg.AttemptedPackage == found.Item.Digest)
            {
                updateState = T("upgradeRetry");
                if (!manual) Notice("AETHER", updateState);
                return;
            }
            if (manual || updateReady) return;
            Notice("AETHER", T("updateAvailable") + "  ·  " + found.Item.Label);
        }
        catch (Exception ex) when (Fault.Recoverable(ex))
        {
            if (ex is not OperationCanceledException)
            {
                Diagnosis.Note(DiagnosticKind.UpdateFailed, ex);
                offered = null;
                updateReady = installAtExit = canResume = false;
            }
            updateState = cancel.IsCancellationRequested ? T("cancelled") : T("checkUnavailable") + " " + Error(ex);
            return;
        }
        finally { transfer = null; if (!closing) refreshUpdate?.Invoke(); }
        if (cfg.AutoUpdates && !closing) await DownloadUpdateAsync(true);
    }

    async Task DownloadUpdateAsync(bool automatic)
    {
        if (studio || closing || offered is not { } target || transfer != null || applyingUpdate || profileBusy) return;
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(life.Token);
        cancel.CancelAfter(TimeSpan.FromMinutes(30));
        transfer = cancel;
        metrics = default;
        updateState = T("downloading");
        refreshUpdate?.Invoke();
        var report = new Progress<(long Done, long Total, double Rate)>(m =>
        {
            if (transfer != cancel || closing) return;
            metrics = m;
            refreshUpdate?.Invoke();
        });
        try
        {
            var path = target.Location;
            Task<HttpResponseMessage> Fetch(long offset, CancellationToken ct) =>
                network.Send(new Uri(target.Item.Asset), false, "", ct,
                    range: offset == 0 ? "" : FormattableString.Invariant($"bytes={offset}-"), github: true);
            await Task.Run(async () =>
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                target.Proof.Require(target.Item);
                db.CheckRelease(target.Item, epoch: target.Proof.Epoch);
                UpdateStore.ValidateTarget(path, existing: true);
                if (File.Exists(path))
                {
                    if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) throw new Fault("folderError");
                    using (var input = File.OpenRead(path))
                    {
                        if (input.Length == target.Item.Size && Convert.ToHexStringLower(await SHA256.HashDataAsync(input, cancel.Token).ConfigureAwait(false)) == target.Item.Digest)
                        {
                            db.CheckRelease(target.Item, true, target.Proof.Epoch);
                            return;
                        }
                    }
                    // Preserve unexpected data. Never overwrite another download or follow a link.
                    File.Move(path, path + "." + Guid.NewGuid().ToString("N") + ".invalid");
                }
                await UpdateStore.Download(path, target.Proof, db, Fetch, cancel.Token, report).ConfigureAwait(false);
            }, cancel.Token);
            cancel.Token.ThrowIfCancellationRequested();
            updateReady = true;
            installAtExit = automatic && cfg.AutoUpdates && cfg.DeferredPackage != target.Item.Digest;
            canResume = false;
            updateState = T("verified");
            Notice("AETHER", target.Item.Label + "  ·  " + T(installAtExit ? "upgradeScheduled" : "verified"));
        }
        catch (Exception ex) when (Fault.Recoverable(ex))
        {
            updateState = cancel.IsCancellationRequested ? T("cancelled") : Error(ex);
            if (ex is not OperationCanceledException) Diagnosis.Note(DiagnosticKind.UpdateFailed, ex);
            canResume = false;
            if (!closing)
            {
                try { canResume = db.PendingDownload()?.Target == UpdateStore.TargetId(target.Location, target.Item); }
                catch (Exception error) when (Fault.Recoverable(error)) { Diagnosis.Note(DiagnosticKind.UpdateFailed, error); }
            }
        }
        finally { transfer = null; if (!closing) refreshUpdate?.Invoke(); }
    }

    async Task InstallUpdateAsync(bool onClose)
    {
        if (transfer != null || applyingUpdate || profileBusy || !updateReady || offered is not { } target || !CanUpdate) return;
        bool handoff = false;
        try
        {
            applyingUpdate = true;
            Root.IsHitTestVisible = false;
            updateState = T("upgradePreparing");
            metrics = default;
            refreshUpdate?.Invoke();
            // Always require a still-published release and current non-revoked signer.
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(life.Token);
            timeout.CancelAfter(TimeSpan.FromMinutes(4));
            var latest = await UpdateFeed.Discover(db, cfg.BetaUpdates, FetchUpdate, timeout.Token);
            if (latest?.Item.Digest != target.Item.Digest || latest.Item.Label != target.Item.Label)
                throw new Fault("olderRelease");
            if (!CanUpdate || db.Jobs().Any(j => j.State == "queued" && j.Start <= Clock.Now + 240 && j.End > Clock.Now))
                throw new Fault("updateBusy");
            // Include the attempted digest in the snapshot so rollback cannot loop.
            cfg.AttemptedPackage = target.Item.Digest;
            db.Save(cfg);
            await UpdateApply.LaunchAsync(target.Location, latest.Envelope, timeout.Token);
            handoff = true;
        }
        catch (Exception ex) when (Fault.Recoverable(ex))
        {
            Diagnosis.Note(DiagnosticKind.UpdateFailed, ex);
            updateState = Error(ex);
            if (ex is Fault { Message: "mismatch" or "olderRelease" or "signatureFailed" or "updateExpired" })
            {
                updateReady = installAtExit = canResume = false;
                offered = null;
            }
        }
        finally
        {
            applyingUpdate = false;
            if (handoff || onClose)
            {
                installAtExit = false;
                await Shutdown();
            }
            else
            {
                Root.IsHitTestVisible = true;
                refreshUpdate?.Invoke();
            }
        }
    }
}

#else
using static AETHER.Ui;
[assembly: System.Runtime.InteropServices.DefaultDllImportSearchPaths(System.Runtime.InteropServices.DllImportSearchPath.System32)]
namespace AETHER;

public sealed partial class MainWindow
{
    // Keep profile backup and normal window-close guards independent of the
    // release updater. This preview has no scheduler or network client for it.
    static bool applyingUpdate => false;
    static bool installAtExit => false;
    static CancellationTokenSource? transfer => null;
    Task<bool> ConfirmStartupAsync() => Task.FromResult(!closing);
    void StartUpdateChecks() => cfg.AutoUpdates = cfg.BetaUpdates = false;
    bool RecordingBusy => capture != null || startingCapture || !recordingChange.IsCompleted || PlannerBusy;
    bool CanUpdate => !studio && !closing && !RecordingBusy && !dialogActive &&
        current == null && tiles.Count == 0 && !slot.Opening && !retiring.Any(t => !t.IsCompleted) &&
        welcome?.ImportBusy != true && !ListingsBusy;

    async Task RequestCloseAsync()
    {
        if (!closing && !profileBusy) await Shutdown();
    }

    void ShowUpdates()
    {
        var page = Page19();
        page.Children.Add(Hint17("AETHER  " + BuildNumber.Current.Label, true));
        var edition = L("Lokaler Build","Local build");
        page.Children.Add(Hint17(edition + "  ·  " + (Preview.Portable ? "Portable" : L("Installiert","Installed")) + "  ·  Windows x64"));
        page.Children.Add(Hint17(L("In diesem lokalen Build sind Online-Updates deaktiviert.",
            "Online updates are disabled in this local build.")));
        OpenRail(L("Version und Updates","Version and updates"), page, "updates", 470);
    }
}

#endif
