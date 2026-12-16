# Changelog

All notable changes to the **Wifi Analyzer and Hotspot** project are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

---

## [Unreleased]

---

## [v1.14.2] - 2026-12-16

### Fixed
- **The 16/24/32-device hotspot limit never took effect.** `icssvc` caches `WifiMaxPeers` at service start, but `ApplyWifiMaxPeers` skipped the restart whenever the registry already contained the requested value, so Windows kept enforcing the default 8 clients. The app now compares the registry value with the limit the running service actually enforces (`NetworkOperatorTetheringManager.MaxClientCount`) and restarts `icssvc` before tethering starts when they differ. Still deferred while a hotspot is live, so connected clients are not dropped.
- **Clear error for unsupported uplinks.** When Windows cannot share the current connection (USB-tethered RNDIS phone returns `0x80070490`), the start message now says to connect Wi-Fi or Ethernet instead of showing a bare hazard and `Element not found.`

---

## [v1.14.1] - 2026-12-15

### Fixed
- **Hotspot start failed with `⚠ Could not configure hotspot access point (E_FAIL)` when Windows had no readable saved access-point config.** `ConfigureAccessPointInProcessAsync` now falls back to a fresh `NetworkOperatorTetheringAccessPointConfiguration` instead of aborting, and the post-apply readback tolerates an unreadable config. The saved SSID/password/band are written and the hotspot starts normally. Verified end-to-end through `HotspotService` (configure → start → On → stop → Off).

---

## [v1.14.0] - 2026-12-15

### Added
- **Hotspot Capacity beyond 8 Devices (`HotspotService.ApplyWifiMaxPeers`):**
  - Added a **Max Connected Devices** setting (8 / 16 / 24 / 32) that writes the `icssvc` `WifiMaxPeers` DWORD to lift Windows' hard 8-client Mobile Hotspot cap, clamped to 8–128. `icssvc` is restarted only when tethering is not live; a change requested during an active hotspot applies on the next start. Windows ignores the value for cellular (SIM) sharing.
- **Master QoS Switch (`HotspotPriorityService.EnableQos`, `Hotspot.IsHotspotQosEnabled`):**
  - Added a **QoS Traffic Shaping** on/off switch. OFF removes every app-created shaping/tagging policy (`Hotspot_QoS_*`, `Hotspot_Prio_*`, `Hotspot_Transit_*`, `Hotspot_Browser_*`, `Hotspot_PC_Bufferbloat_*`), skips per-client caps/priorities and anti-bufferbloat, and leaves `Hotspot_Block_*` (block/pause) untouched. Per-client QoS and priority controls are disabled while OFF.

### Changed
- Bumped to v1.14.0 across csproj, manifest, installer, XAML fallbacks and `SelfCheck`.

---

## [v1.13.0] - 2026-12-12

### Added
- **Floating Network Info HUD (`NetworkInfoWindow.xaml`, `Services/NetworkMonitorService.cs`):**
  - Added a compact always-on-top, draggable, borderless window showing the public IPv4 address (cached 5 min, manual refresh + copy, offline fallback) and the live negotiated link speed (1 Gbps / 100 Mbps / 10 Mbps, with active interface detail) sourced from the existing per-second stabilizer tick.
  - Opened automatically at startup and on demand from the new main-window 🌐 header button or tray menu item; closing hides it (position kept for the session) and app exit closes it cleanly.

---

## [v1.12.0] - 2026-12-06

### Added
- **Real Per-Client Hotspot Traffic Monitoring (`HotspotTrafficMonitor.cs`, `HotspotService.cs`):**
  - Added an in-process elevated IPv4 raw socket packet tap (`SIO_RCVALL` bound to `ActiveHotspotGatewayIp`) parsing per-IPv4 download (`DstIP`) and upload (`SrcIP`) byte counters so each Hotspot device displays its genuine real-time `↓` / `↑` speed and cumulative session usage instead of even-split estimates.
  - Added explicit `~est.` labeling when falling back before the first captured packet, live throughput reporting in the `SPEED` column (`TotalRate` when transferring, `Idle • <rtt> ms` when quiet), and sustained-rate QoS bypass detection (`⚠ Above QoS Cap (OS bypassed)`).
- **Post-Restart Boot Grace, DHCP Wait & Wake Re-Attach (`ConnectionStabilizerService.cs`, `MainViewModel.cs`):**
  - Added `ApplyStartupBootGraceIfNeeded` (`Environment.TickCount64 < 120s`) and `IsWifiNegotiatingDhcp` gating (`169.254.x.x` APIPA / pending gateway deferral) so fresh OS restarts and post-sleep handshakes are never interrupted mid-DHCP by false drop recoveries.
  - Added a single-shot post-wake re-attach check for `SecureConnect` when Windows drops association after sleep and leaves the radio on.

### Fixed
- **Hotspot Byte Directionality & NetQoS Diagnostics (`HotspotService.cs`):**
  - Fixed inverted SoftAP fallback byte counters (`BytesSent` = Host → Client Download `↓`, `BytesReceived` = Client → Host Upload `↑`).
  - Fixed `ApplyCombinedClientNetQos` cleanup filter (`IPDstPrefixMatchCondition` / `IPSrcPrefixMatchCondition` matching `{ip}/32` with `-NetworkProfile All`), checked `ms_pacer` binding and Windows Edition (`IsWindowsHomeEdition`) before claiming verification, and prevented caching un-enforced Home/disabled-pacer caps.
  - Expanded `Services/SelfCheck.cs` with assertions for `HotspotTrafficMonitor`, fallback directionality, NetQoS script generation & SKU diagnostics, and `v1.12.0` alignment.

---

## [v1.11.3] - 2026-12-03

### Changed
- **Installer-Based Self-Updater & Auto-Launch (`AppUpdateService.cs`, `installer/WifiAnalyzerHotspot.iss`):**
  - Switched `AppUpdateService.DownloadAndVerifyAsync` to download **only** the versioned Inno Setup installer (`WifiAnalyzerHotspotSetup_<X.Y.Z>.exe`) from GitHub `origin/main` instead of the full 27.8 MB executable, verified by Windows PE header, size, Git blob SHA-1, and `FileVersionInfo`, cleaning any older staged `.exe` installers before downloading.
  - Updated `LaunchUpdaterAndPrepareRestart` / `BuildUpdaterScript` to wait cleanly for the exiting process (with 15s force-exit guard and mutex handoff), unblock the downloaded installer, and auto-launch `WifiAnalyzerHotspotSetup_<ver>.exe /SP- /SILENT /SUPPRESSMSGBOXES /NORESTART /AUTOUPGRADE` (or `/AUTOUPGRADEMINIMIZED`) with logging to `updates\updater.log` and `updates\install.log` plus registry-guided fallback launch verification.
  - Added Inno Setup `[Run]` and `[Code]` rules (`postinstall skipifsilent shellexec` for interactive installs + `/AUTOUPGRADE` / `/AUTOUPGRADEMINIMIZED` with `shellexec` for silent upgrades) so upgrading ALWAYS starts the new `WifiAnalyzerHotspot.exe` version cleanly.

---

## [v1.11.2] - 2026-12-03

### Changed
- Bumped application version, manifest, installer metadata, and XAML fallbacks to `v1.11.2` and rebuilt standalone and Inno Setup distribution packages.

---

## [v1.11.1] - 2026-12-03

### Fixed
- **XAML Version Binding & Stale Fallback Strings (`SecureConnectWindow.xaml`, `MainWindow.xaml`):**
  - Bound `SecureConnectWindow.Title` dynamically to `{Binding AppVersion}` via `StringFormat` so the Secure Connect mini-window never displays a stale hardcoded version, and updated all `MainWindow.xaml` / `SecureConnectWindow.xaml` fallback values from `v1.10.2` to `v1.11.1`.
- **Installer Running-Instance Detection & Build Script Sync (`installer/WifiAnalyzerHotspot.iss`, `build_installer.cmd`, `SelfCheck.cs`):**
  - Added `AppMutex=WifiAnalyzerHotspot_SingleInstance_Mutex_Bisrat24` to `installer/WifiAnalyzerHotspot.iss` so upgrades and uninstalls detect a running or tray-minimized elevated app before writing `{app}\WifiAnalyzerHotspot.exe`.
  - Updated `build_installer.cmd` to read `AppVersion` directly from `installer/WifiAnalyzerHotspot.iss` instead of hardcoding `1.11.0`, and extended `SelfCheck` assertions to verify `AppMutex` and XAML version alignment.

---

## [v1.11.0] - 2026-12-03

### Added
- **Inno Setup Installer (`installer/WifiAnalyzerHotspot.iss`, `build_installer.cmd`):** Produces `WifiAnalyzerHotspotSetup_1.11.0.exe` with `AppVersion`/`VersionInfoVersion` metadata, Apps & Features registration, Start Menu and uninstall shortcuts, installing to the writable `%LOCALAPPDATA%\Programs\WifiAnalyzerHotspot` so the existing in-place self-updater keeps working. `build_installer.cmd` publishes the standalone exe and compiles the installer with Inno Setup 6.
- **Self-Check:** Added assertions that `app.manifest` and the installer `#define AppVersion` stay aligned with `MainViewModel.AppVersionString`.

### Fixed
- **Hotspot creation timeouts (`MainViewModel.cs`, `HotspotService.cs`):**
  - `ToggleHotspotAsync` now checks `OptimizeHotspotDhcpAsync` and `ConfigureHotspotAsync` results and aborts with the real error instead of starting tethering with unverified credentials.
  - `ConfigureAccessPointInProcessAsync` raises its WinRT limit from 5s to 12s, falls back to 2.4 GHz only for band failures (not for any exception), and returns distinct timeout/configuration errors.
  - `StartHotspotCoreAsync` and `ResetAndRecreateHotspotCoreAsync` use a single bounded retry with freshly created tethering managers while polling operational state, eliminating false timeouts from a stale `InTransition` report and giving actionable `TimeoutException` messages.
  - The 24/7 always-on guard applies a 30-second restart cooldown; `RunCommand` drains child output asynchronously and the hotspot lifecycle semaphore wait is time-bounded so a hung OS call cannot block later toggles.
- **Version & publishing:** Bumped all version references to `1.11.0`, corrected stale `app.manifest` (`1.7.4.0`), kept `publish.cmd` on the proven single-file framework-dependent settings (self-contained produced a 213 MB binary that crashed on startup), and removed stale `WifiAnalyzerHotspot.exe.old` (v1.1.1).

---

## [v1.10.2] - 2026-12-03

### Fixed
- **Self-Update Restart Reliability (`AppUpdateService.cs`, `App.xaml.cs`, `MainViewModel.cs`):**
  - Released `_singleInstanceMutex` cleanly via `ReleaseSingleInstanceMutex()` inside `App.ShutdownForUpdate()` before the old process finishes disposing, preventing single-instance mutex collisions when the newly swapped binary launches.
  - Detached `apply_update.ps1` via `UseShellExecute = true` + `WindowStyle = ProcessWindowStyle.Hidden` + explicit `WorkingDirectory` instead of child-bound `UseShellExecute = false`, added a 15s wait + `Stop-Process -Force` safety guard against hung shutdown hooks, renamed `$target` to `.bak` before swapping, unblocked the downloaded binary (`Unblock-File`), set explicit `-WorkingDirectory` + `ProcessStartInfo` fallback on relaunch, and logged execution to `updates\updater.log` (preserved across `CleanupOldUpdateArtifacts()`).
  - Ensured manual update clicks (`isManual == true`) always relaunch visibly in the foreground instead of silently inheriting `--minimized`, while keeping tray minimization only for background automatic updates.
  - Added `SelfCheck` assertions covering `AppUpdateService.BuildUpdaterScript` (force-exit guard, `Unblock-File`, `WorkingDirectory`, `updater.log`, and `--minimized` gating) and `v1.10.2` consistency.

---

## [v1.10.1] - 2026-12-03

### Fixed
- **Updater Proxy Support, Integrity & Writeability Checks (`AppUpdateService.cs`):**
  - Wired `AppSettingsModel` manual/system proxy configuration (`CreateHttpHandler`) into all GitHub update checks and binary downloads instead of bypassing configured proxies.
  - Replaced silent `catch` swallowing around the GitHub Git Trees API checksum lookup with explicit error reporting (`Could not verify GitHub release checksum`), surfaced clearer two-commit push-lag messaging when `.csproj` leads `WifiAnalyzerHotspot.exe`, and added an executable folder writeability check inside `CanSelfUpdateRunningExecutable` before downloading.
- **Tray Restart Visibility, Deferred Auto-Install & Reactivity (`MainViewModel.cs`, `MainWindow.xaml.cs`):**
  - Preserved actual window hidden/tray visibility across automatic self-update restarts (`Application.Current?.MainWindow?.IsVisible == false`) instead of relying solely on initial launch flags.
  - Completed deferred automatic updates automatically (`TryApplyDeferredAutoUpdate`) as soon as active Hotspot or Speed Test sessions become idle, and reacted immediately in `SaveSettingsCommand` when enabling auto-check or automatic install mode.
  - Auto-scrolled Settings Modal directly to `ApplicationUpdatesSection` when opening updates from the Sidebar badge, Banner button, or tray menu.

### Added
- **Tray Update Menu & Staged Labels (`TrayIconManager.cs`, `MainWindow.xaml`):**
  - Added `"⬆ Check for Updates"` to the system tray context menu, tray balloon notifications when updates are detected while minimized, dynamic `"Restart & Install"` labels for staged binaries, and `SelfCheck` assertions for proxy handler construction and staged state.

---

## [v1.10.0] - 2026-12-03

### Added
- **GitHub Release Update Checker & Self-Updater (`AppUpdateService`, `MainViewModel`, `MainWindow.xaml`):**
  - Added HTTPS update checking against `origin/main` (`WifiAnalyzerHotspot.csproj` + `CHANGELOG.md`) with SemVer comparison (`IsNewerVersion`), live release notes extraction (`ExtractReleaseNotesForVersion`), automatic launch + 6-hour background checks (`AutoCheckForUpdates`), and manual **Check for Updates Now** triggers.
  - Added both **Manual (`Notify & Click to Update`)** and **Automatic (`Download & Install When Idle`)** update modes in `AppSettingsModel` and **Settings Modal → Section 5: Application Updates**.
  - Added 3-layer pre-install verification in `AppUpdateService.DownloadAndVerifyAsync` checking Windows PE (`MZ`) header, `FileVersionInfo >= RemoteVersion`, expected byte size, and Git blob SHA-1 (`ComputeGitBlobSha1Hex`) via the GitHub Git Trees API.
  - Added an active-session safety deferral when Mobile Hotspot, Speed Test, or Secure Connect handovers are running (preventing mid-session client drops), a 5-second cancelable auto-update countdown banner, a clickable Sidebar `⬆ NEW` badge, and a detached PID-synchronized swap/relaunch script (`LaunchUpdaterAndPrepareRestart`) with `.bak` rollback and startup cleanup in `App.xaml.cs`.
  - Expanded `Services/SelfCheck.cs` with unit assertions for SemVer comparison, `.csproj` parsing, changelog section extraction, Git blob SHA-1 computation, update settings modal isolation, and `v1.10.0` consistency.

---

## [v1.9.1] - 2026-12-02

### Fixed
- **Post-Sleep / Modern Standby Wi-Fi Connect-Disconnect Loop Prevention (`ConnectionStabilizerService`, `NativeWlanService`, `SecureConnectService`, `MainViewModel`):**
  - Added `SystemEvents.PowerModeChanged` (`Suspend`/`Resume`) lifecycle handling plus S0ix Modern Standby time-jump detection (`>12s` loop gap) with a **25-second post-wake stabilization grace window** across Connection Stabilizer (Keep-Alive & Active Reconnect), Smart Auto-Roaming, Secure Connect MicroPulse, and Hotspot 24/7 Watchdog so Windows WLAN firmware/DHCP finish waking before any recovery runs.
  - Sanitized `Stabilizer.TargetSsid` via `ConnectionStabilizerService.IsPlaceholderTarget` (filtering `"Not Connected"`, `"Disconnected*"`, `"No Wi-Fi Adapter"`, `"Africa"`) and respected manual user disconnects (`UserDisconnectedWifi`) plus Wi-Fi Radio OFF / Associating states so Stabilizer no longer fires repeated `netsh interface set interface <Wi-Fi> disabled/enabled` NIC resets after waking.
  - Updated `Adapter Reset` strategy on Wi-Fi to attempt soft re-association (`ConnectToWifiAsync`) first and only fall back to NIC disable/enable when a real target SSID fails soft recovery.
  - Fixed `NativeWlanService.TryOpen` handle leaks when `WlanEnumInterfaces` temporarily returns `0` interfaces during wake/reset, added `TryOpenWithWakeRetryAsync` (up to `3s`) and `WlanConnect` `ERROR_NOT_READY`/`ERROR_INVALID_STATE` retry, suppressed benign disconnected `ERROR_INVALID_STATE` (`5023`) query log spam, and added `SecureConnectService.ReassertPowerPolicyOnWake()` to non-disruptively verify `powercfg` after sleep.
  - Added `SelfCheck` assertions for placeholder target detection and suspend/wake grace state, and bumped version to `v1.9.1`.

---

## [v1.9.0] - 2026-12-02

### Fixed
- **Eliminated Wi-Fi Adapter Enable/Disable Reset Loops in Secure Connect:**
  - Replaced `Set-NetAdapterAdvancedProperty` in `SecureConnectService.SetFullPowerMode` with non-disruptive `powercfg` 802.11 PSP index `0` and conditional `Disable-NetAdapterPowerManagement` (`BuildSafePowerCommand`), stopping miniport driver disable/enable resets on toggle, launch, and exit.
  - Awaited `App.StartupRestoreTask` before applying startup Secure Connect power mode (`MainViewModel.cs`) to eliminate startup power-restore race conditions.
  - Replaced temporary/ephemeral profile deletion mid-connection (`WlanDeleteProfile` / `netsh wlan delete profile` in `finally`) with persistent per-user Windows WLAN profiles (`ConnectWithUserProfileAsync`), rolling back only when a newly created profile fails to associate.
  - Added Wi-Fi-only adapter resolution (`NativeWlanService.EnumerateWifiInterfaces`, `IsWifiNic` filter in `SelectInterface`, and `ResolveSecureConnectWifiAdapter`) so Ethernet fallback adapter names never leak into Wi-Fi or `netsh wlan` commands.
  - Serialized native connect/disconnect calls with `_connectLock`, wrapped all Secure Connect & Smart Roam transitions with `_isUserActionInProgress` and `ConnectionStabilizerService.BeginSecureConnectHandover()`/`EndSecureConnectHandover()` (preventing Stabilizer NIC resets during handovers), throttled idle `WlanScan` sweeps while connected on Secure Connect, and kept `SavedProfiles` availability/signal live-synced (`ReconcileSavedProfilesLiveState`) on every scan.

### Added
- **Complete Secure Connect Capabilities & Mini-Window Parity:**
  - Added real-time Wi-Fi radio/adapter state detection (`WLAN_INTERFACE_INFO.State` + `wlan_intf_opcode_radio_state`), a dedicated **Wi-Fi Adapter** selector, and a one-click **Turn Wi-Fi ON** radio recovery button (`NativeWlanService.SetRadioPowerAsync`).
  - Exposed explicit **Anti-PSP Full Power** and **Prefer 5 / 6 GHz Dual-Band APs** toggles, real PHY link speed (`RxRateMbps`/`TxRateMbps` in `PhyLinkRateText`), inline **Captive Portal Login** button, and Hotspot active coexistence notice.
  - Added **Join Hidden / Manual Wi-Fi Network** forms (`MainWindow.xaml`, `SecureConnectWindow.xaml`), **Update Password (`✎`)** action with automatic wrong-password prompt recovery, clean Enterprise (802.1X) handling, incremental Windows WLAN profile sync, and full Mini-Window **Saved Profiles & Auto-Roaming** parity (Reveal/Copy Key, `In range %`, Edit Key, and Roaming preference controls).
  - Expanded `Services/SelfCheck.cs` with coverage for non-disruptive power scripts, `SavedProfiles` live reconciliation, dual-band preference, Stabilizer handover suppression, and `v1.9.0` consistency.

---

## [v1.8.1] - 2026-12-02

### Fixed
- **Dropdown Color Contrast & Editable `ComboBox` Styling (`App.xaml`, `MainWindow.xaml`):**
  - Replaced all 16 remaining `Foreground="#000000"` overrides on dark-themed `<ComboBox>` controls across Connected Clients, Hotspot, Watchdog, Anti-Bufferbloat, Band Steering, Keep-Alive, Auto-Reconnect, Log Limits, and Captive Portal settings with crisp light text (`#F8FAFC`).
  - Strengthened global `ComboBox` and `ComboBoxItem` dark styles in `App.xaml` with explicit `TextElement.Foreground` bindings (preventing DataGrid cell foreground overrides), darker `#111522` popup surfaces with `#3B496B` borders, high-contrast `#253454` hover and `#133B52`/`#00E5FF` selected highlights, and readable `IsEnabled="False"` muted states (`#94A3B8`).
  - Added `PART_EditableTextBox` template support and `IsEditable="True"` triggers in the global `ComboBox` `ControlTemplate` so editable dropdowns (`BufferbloatLineSpeed`, `KeepAliveTarget`) render white text and cyan carets properly.
  - Bumped application version to `v1.8.1`.

---

## [v1.8.0] - 2026-12-02

### Added
- **Security, State Integrity & Settings Modal Isolation:**
  - Zeroed unmanaged DPAPI buffers (`inBlob.PbData`, `outPtr`) and managed plaintext arrays inside `DpapiSecret`; redacted `<keyMaterial>` elements in `NativeWlanService.RedactKeyMaterial` / `LogProfileXml`.
  - Added `.bak` rollback safety and `LoadInternal(out bool loadFailed)` protection in `SecureConnectProfileStore` so temporary read/decryption errors never wipe saved profiles on `Upsert`/`Remove`.
  - Scoped `SystemRestoreService.RunPending()` removals to the exact staged entry snapshot and added `LegacyAdapterBoosterService` full registry/AutoTuning backup & restore (`SystemRestoreService`).
  - Added `AppSettingsModel` modal staging (`CloneModalSettings`, `CopyModalSettingsFrom`, `ResetModalSettingsToDefaults`) so Settings Cancel discards edits and Settings Reset stays isolated from Hotspot client rules.
  - Added UI controls for optional manual proxy credentials (`ProxyUsername`/`ProxyPassword`), `MinimizeToTrayOnClose`, and a mini-window toggle for **Saved Profiles & Auto-Roaming** in `SecureConnectWindow.xaml`.
  - Expanded `Services/SelfCheck.cs` with coverage for OWE/TKIP/Hidden profile XML, passphrase redaction, QR V7 Mask-0 & V8–V10 capacity/overflow, `KeepAliveScheduler` backoff jitter, bonded 5 GHz channel analysis, modal reset isolation, and `v1.8.0` consistency.

### Changed
- **RF Spectrum Analyzer, Speed Test & Live Telemetry Refinement:**
  - Upgraded `ChannelAnalysisService` with full 20/40/80/160/320 MHz primary/bonded overlap accounting on 5 GHz and 6 GHz, 2.4 GHz ch 12–14 ratings, DFS labels, and non-DFS 5 GHz SoftAP steering preference.
  - Updated `SpectrumCanvas` (`ClipToBounds`, live DPI lookup, `DataRevision`, visual center placement for bonded channels, clamped labels) and `RssiTimelineCanvas` (`Loaded` re-attachment, frozen brushes, single-sample dot).
  - Enhanced `WifiScannerService` with GUID/MAC adapter correlation, Ethernet uplink fallback, IPv4 subnet/DNS/DHCP details, post-block band/frequency resolution, and `_hardwareScanLock` throttling.
  - Refined `SpeedTestService` (single fastest server ping/jitter, `≥10 MB` download probe filter, streaming upload via `ProgressPayloadContent`, offline `SpeedTestStage.Failed`), `SpeedGauge` dynamic up-to-1000 scaling, `NetworkMonitorService` IPv4+IPv6 stats excluding virtual Hotspot/VPN adapters, and MainViewModel rolling 300-packet RTT histogram + off-UI ping with `↺ Reset`.
- **Hotspot, NetQoS, Legacy Boosters & Zero-Latency DNS:**
  - Migrated Hotspot Start, Stop, Configure, and Reset operations in `HotspotService` to in-process WinRT (`NetworkOperatorTetheringManager`), removing repeated PowerShell subprocess spawns, and propagated dynamic `DetectOptimalIcsSubnet()` across `HotspotPriorityService`, `SetGuestIsolationAsync`, `HotspotDnsCacheService`, and `NativeArpHelper`.
  - Unified per-client QoS bandwidth caps and 802.1p/DSCP priorities (`Hotspot_QoS_*` + `Hotspot_Prio_*`) with IP resolution before validation, inherited Anti-Bufferbloat clamping, and non-colliding `Hotspot_PC_Bufferbloat_Up` / `Hotspot_Browser_*` precedence; batched block/unblock/disconnect operations.
  - Scoped `App.AcquireSystemWakeLock` strictly to active `Hotspot.IsRunning && NeverSleep247Hotspot`, preserved paused-client state across starts, cleared uptime on external OS shutdown, and upgraded `QrCodeService` to Version 1–10 with 8-mask ISO penalty evaluation.
- **Connection Stabilizer, Secure Connect, Auto-Roaming & System Tray UI:**
  - Implemented `IDisposable` on `ConnectionStabilizerService`, wired `UseHttpHeadCaptivePortal` (with HTTP 403/405 GET fallback), `AutoDetectCaptivePortalRedirect`, `ProbeTimeoutMs`, `KeepAliveTarget` honoring, dual-stack IPv4/IPv6 checks, `KeepAliveScheduler` backoff jitter, and Secure Connect fallback in `ConnectToWifiAsync`.
  - Added full `OWE` (`IsSecured = false`), `WPA-Personal`, `TKIP`, and hidden `<nonBroadcast>true</nonBroadcast>` support in `SecureConnectService` / `WifiNetwork`; fixed `NativeWlanService.SelectInterface` and strength-before-distinct ordering; added 2-sample dwell guard and success-gated cooldown to `CheckSmartAutoRoamingAsync`.
  - Froze `Converters.cs` brushes, added global dark `ComboBox` styling in `App.xaml`, fixed `--minimized` silent tray startup, added `ChangeWindowMessageFilterEx` for cross-privilege `WM_SHOWME`, and enhanced `TrayIconManager` with dynamic tooltip/Hotspot toggle and proper hook disposal.
  - Bumped application version to `v1.8.0` across title bars, sidebar badges, `MainViewModel.AppVersionString`, assembly metadata, and `SelfCheck`.

### Fixed
- Fixed duplicate XAML `Command` double-toggle on `ForceMaxWifiPower` and `EnableLegacyAdapterBoost` checkboxes, removed raw `TargetSsid = "Africa"` default, serialized `StartupTask` registration, and fixed `Stabilizer.PropertyChanged` allowlist guard so 1-second metrics updates no longer trigger background DPAPI settings writes.
- Fixed UDP/TCP port-53 exclusive binding & `SIO_UDP_CONNRESET` handling in `HotspotDnsCacheService`, prevented caching `TTL=0` DNS records, fixed `SCORE` header vertical clipping in Ratings grids, and eliminated EDNS suffix cache pollution.

---

## [v1.7.9] - 2026-11-30

### Added
- **Force Maximum Wi-Fi Power in Windows Engine:**
  - Automated `powercfg` maximum performance enforcement targeting Wireless Adapter Settings (`19cbb8fa-5279-450e-adf0-77a9b699e642` / `12bbebe6-58d6-4636-95bb-3217ef867c1a` index `0` for AC and DC), completely disabling 802.11 Power Saving Polling (PSP).
  - Automatically unchecks "Allow the computer to turn off this device to save power" across physical and virtual Wi-Fi adapters via `Disable-NetAdapterPowerManagement`.
  - Disables USB Selective Suspend in driver hardware registry nodes (`DisableSelectiveSuspend = 1`, `SelectiveSuspend = 0`), preventing USB Wi-Fi dongles from experiencing bus voltage drops and RF transmission throttling.
  - Automatically scales driver-level transmit power to 100% maximum EIRP output (`*TxPowerLevel = 100`, Intel `TransmitPower = 5`, Realtek `TxPower = 100`).
  - Added dedicated **Force Maximum Wi-Fi Power** toggle card and `⚡ MAX POWER (100% Tx)` hero status badge in the Hotspot and Low-Latency panels.
- **Legacy Wi-Fi Hardware Accelerator & Desktop Antenna Booster (`LegacyAdapterBoosterService`):**
  - **LSO & RSC Hardware Offload Bypass:** Disables broken hardware Large Send Offload (`Disable-NetAdapterLso`) and Receive Segment Coalescing (`Disable-NetAdapterRsc`) on legacy Wi-Fi adapters, offloading packet fragmentation to the host CPU to eliminate on-chip FIFO queue overflow drops and throughput collapse on older USB dongles.
  - **400ns Short Guard Interval (`ShortGI`):** Automatically enables `ShortGI` in driver registry configurations, delivering an instant +11% PHY data rate boost on 802.11n radios.
  - **SharedAccess MTU Clamping:** Clamps SoftAP adapter MTU to 1472 bytes to eliminate Path MTU black-hole packet drops and fragmentation over NAT.
  - **SISO Bufferbloat Sizing:** Sets TCP window autotuning level to `restricted` during legacy boost to prevent bufferbloat queue collapse on low-MIMO links.
- **Desktop Chassis RF Shadowing Alert Banner:**
  - Continuously monitors client SNR and data flow; if connected clients experience degraded signal (<45% SNR) while near the desktop, displays a prominent amber warning explaining metal PC case RF absorption with advice to elevate the antenna via a USB extension cable.
- **Automated Self-Check Verification:** Added regression test assertions for Force Maximum Wi-Fi Power defaults, Legacy Wi-Fi Hardware Accelerator defaults, and `v1.7.9` version code consistency.

### Changed
- Promoted project release to `v1.7.9` across window title bars (`WiFi Analyzer & Hotspot Pro (v1.7.9)`), companion mini-window (`Secure Connect — AnyConnect Wi-Fi Manager (v1.7.9)`), top header controls, sidebar branding badges, application manifest, assembly metadata, and self-check test suite.

---

## [v1.7.8] - 2026-11-30

### Added
- **Configurable Scan Cadence Presets & Battery-Aware Polling:**
  - Added user-selectable scan cadence dropdown in the top header toolbar: `2s (Ultra-Fast)`, `4s (Balanced • Recommended)`, `10s (Power-Saver)`, and `Manual Only`.
  - Integrated native Win32 `GetSystemPowerStatus` battery check: when running on DC battery power with remaining charge under 25%, automatically throttles high-frequency scanning to 10 seconds to conserve battery life and illuminates a prominent `⚡ Power-Saver` indicator badge.
  - Automatically suspends high-frequency polling when set to `Manual Only`, reducing CPU and background Wi-Fi radio activity.
  - Dynamically adjusts background scan intervals when switching between the Spectrum Analyzer/Secure Connect tabs and utility tabs to prevent unnecessary netsh spawns.
- **Next-Gen Security Classification (WPA3-SAE, WPA3-Ent, OWE):**
  - Upgraded native WLAN API authentication mapping for DOT11 algorithms: `WPA3-Personal (SAE)`, `WPA3-Enterprise`, `Enhanced Open (OWE)`, and `WPA2/WPA3 Transition`.
  - Added intuitive visual security badges and icons across both the Spectrum Analyzer DataGrid and Secure Connect network cards: `🛡️ WPA3`, `🌐 OWE`, `🔄 WPA2/WPA3`, `🔒 WPA2`, and `🔓 Open`.
- **Smart Auto-Roaming & Strongest-Network Handover with Threshold Preferences:**
  - Added autonomous auto-roaming engine that monitors connection signal quality and performs rapid (<800ms) handover to stronger saved networks when the active link degrades.
  - Configurable signal trigger threshold preferences: `25% (Weak Link Only)`, `35% (Balanced • Recommended)`, `50% (Proactive Roaming)`.
  - Configurable hysteresis delta advantage preferences: `+15% (Aggressive Handover)`, `+20% (Balanced • Recommended)`, `+30% (High Resistance to Flapping)`.
  - Integrated 30-second anti-flapping guard to eliminate rapid bouncing between equidistant access points.
  - Added dedicated **SMART AUTO-ROAMING & STRONGEST-NETWORK HANDOVER** configuration card in the Secure Connect tab and real-time roaming status feedback in both the main window and mini-window.
  - Logs all roaming transitions to the Hotspot & Network Timeline with signal differential analytics.
- **Automated Self-Check Verification:** Added regression test assertions for WPA3/OWE classification, scan cadence presets, battery-aware fallback defaults, smart auto-roaming preferences, and `v1.7.8` version consistency.

### Changed
- Promoted project release to `v1.7.8` across window title bars (`WiFi Analyzer & Hotspot Pro (v1.7.8)`), companion mini-window (`Secure Connect — AnyConnect Wi-Fi Manager (v1.7.8)`), top header controls, sidebar branding badges, application manifest, assembly metadata, and self-check test suite.

---

## [v1.7.7] - 2026-11-29

### Added
- **Real-Time Available Networks Auto-Refresh Engine:** Implemented continuous background checking and auto-refresh for all visible Wi-Fi networks across both the primary application window and the companion mini-window:
  - **Smooth In-Place Reconciliation:** Replaced collection resets with reference-preserving in-place reconciliation in `SecureConnect.AvailableNetworks`, updating live signal strength, channel, band, and security states without UI flickering, focus disruptions, or scroll-position jumping.
  - **Synchronized Airwave Polling (4s Cadence):** Aligned the scanning timer to a consistent 4-second cadence across the Wi-Fi Spectrum Analyzer and Secure Connect tabs, automatically propagating fresh scan results into available networks.
  - **Fast Hardware Probe Refresh (`WlanScan`):** Lowered hardware scan throttling from 20 seconds to 4 seconds, actively triggering 802.11 probe frames on Wi-Fi interfaces so newly powered-on access points and mobile hotspots appear within seconds.
  - **Dedicated Auto-Refresh Controls & Telemetry:** Added `Auto (4s)` / `Auto-Refresh` toggles and real-time status indicators ("Updated: HH:mm:ss") in the Secure Connect tab and Mini-Window toolbar.
  - **Persistent Settings:** Added `AutoScanEnabled` and `AutoRefreshSecureConnect` persistence to `AppSettingsModel.cs`.
- **Automated Self-Check Verification:** Added regression test assertions for auto-refresh defaults and `v1.7.7` version consistency.

### Changed
- Promoted project release to `v1.7.7` across window title bars (`WiFi Analyzer & Hotspot Pro (v1.7.7)`), companion mini-window (`Secure Connect — AnyConnect Wi-Fi Manager (v1.7.7)`), sidebar branding badges, application manifest, assembly metadata, and self-check test suite.

---

## [v1.7.6] - 2026-11-28

### Added
- **24/7 Always-On Never-Stop Hotspot Engine:** Designed specifically to keep the Windows Mobile Hotspot broadcasting continuously 24/7 without ever timing out or turning off when 0 client devices are connected, allowing it to stay live overnight and ready for the next day:
  - **Registry Timeout Elimination (`PeerlessTimeoutEnabled`):** Overrides Windows default 5-minute idle auto-shutdown by configuring `PeerlessTimeoutEnabled = 0` (DWORD) and `PeerlessTimeout = 120` (maximum fallback) in `HKLM:\SYSTEM\CurrentControlSet\Services\icssvc\Settings` and `SharedAccess\Parameters`, with `PublicConnectionTimeout = 1440` (24 hours).
  - **Win32 System Wake Lock & Away Mode:** Integrates `SetThreadExecutionState` with `ES_CONTINUOUS | ES_SYSTEM_REQUIRED | ES_AWAYMODE_REQUIRED` whenever the Hotspot is active, preventing Windows from entering Modern Standby or sleeping while preserving background network processing and Wi-Fi transmission with screens off.
  - **Wi-Fi Adapter Power Management Disabling:** Runs `Disable-NetAdapterPowerManagement` on the physical and virtual Wi-Fi adapters, preventing Windows from putting the radio into low-power selective suspend states.
  - **Active Anti-Idle Heartbeat Pulse:** Implemented `HotspotService.SendAntiIdlePulseAsync()` transmitting periodic UDP discard keep-alive frames every 30 seconds across the SoftAP gateway (`192.168.137.1`), resetting virtual network driver inactivity timers in kernel space when 0 devices are connected.
  - **Autonomous Watchdog Reactivation:** The background watchdog immediately detects if external OS power-state changes stopped the hotspot and automatically restarts it within seconds, while respecting explicit user manual stops (`_explicitlyStoppedByUser`).
  - **24/7 Always-On UI Card & Live Badge:** Added a prominent **24/7 ALWAYS-ON** green status badge in the Hotspot hero header and a dedicated toggle card in the Resilience & Watchdog panel.
- **Automated Self-Check Verification:** Added regression test assertions for `NeverSleep247Hotspot` setting defaults and `v1.7.6` version consistency.

### Changed
- Promoted project release to `v1.7.6` across the window title bar (`WiFi Analyzer & Hotspot Pro (v1.7.6)`), companion mini-window, top sidebar branding badges, application manifest, assembly metadata, and self-check test suite.

---

## [v1.7.5] - 2026-11-28

### Fixed
- **Hotspot Single-Radio Hardware Concurrency Conflict Resolver:** Eliminated intermittent hotspot failures where connecting devices could not connect (handshake/DHCP timeouts) or where the hotspot SSID did not appear on other devices:
  - Fixed Single-Channel Concurrency (SCC) frequency synchronization: on single-radio Wi-Fi cards (such as Intel Wi-Fi 6/6E/7, Realtek, Qualcomm), creating a 2.4 GHz SoftAP while connected to an upstream 5 GHz network (or vice-versa) forces the physical radio into Multi-Channel Concurrency (MCC) time-slicing, causing dropped beacon frames and dropped WPA/DHCP packets.
  - Fixed erroneous channel dropdown in `MainViewModel.cs` that mislabeled 5 GHz channels (e.g. Channel 36) as "2.4 GHz Band (Synchronized to Channel 36)", which misled users and internal selection into forcing 2.4 GHz SoftAP mode.
  - Implemented deterministic band resolution (`ResolveTetheringBandEnum`) in `HotspotService.cs` ensuring synchronized 5 GHz Wi-Fi connections enforce `FiveGigahertz` SoftAP mode for zero-drop performance.
  - Added proactive **Hardware Band Conflict Alert Banner** with one-click **⚡ Auto-Sync** button that aligns the hotspot band to the active uplink radio before startup.
  - Added pre-flight conflict protection in `ToggleHotspotAsync()` that automatically synchronizes the band if a single-radio conflict is detected.
- **Regulatory 5 GHz DFS Radar Channel Detection & Advisory:** Automatically detects when the upstream Wi-Fi uplink is on a DFS channel (Channels 52–144) where Windows SoftAP is legally prohibited from beaconing, alerting the user with actionable guidance.
- **Windows ICS DHCP Subnet Collision Prevention:** Added dynamic subnet collision detection (`DetectOptimalIcsSubnet()`). If the upstream gateway or any active interface occupies `192.168.137.x`, the ICS DHCP server automatically shifts to `192.168.173.1` to prevent silent DHCP assignment lockups.
- **Firewall & Routing Hardening:** Added explicit firewall allow rules for incoming UDP 67/68 (DHCP) and UDP 53 (DNS) on all network profiles, and enabled kernel IPv4 packet routing (`IPEnableRouter = 1`).
- **Truthful Live Broadcast Channel Telemetry:** `GetStatusAsync` now queries the actual virtual Wi-Fi Direct adapter via `DetectVirtualHotspotChannel()` first, accurately reflecting whether Single-Channel Concurrency (SCC) or Multi-Channel Concurrency (MCC) is active.

### Changed
- Promoted project release to `v1.7.5` across window title bars (`WiFi Analyzer & Hotspot Pro (v1.7.5)`), companion mini-window, sidebar branding badges, application manifest, assembly metadata, and self-check test suite.

---

## [v1.7.4] - 2026-11-26

### Added
- **Automated Band-Steering Policy Enforcement:** Actively guides dual-band clients to 5 GHz / 6 GHz based on live SNR thresholds (selectable presets: 50% Aggressive, 60% Balanced Recommended, 70% Conservative), with automatic dynamic fallback to 2.4 GHz when clients are distant or signal drops below 45% SNR to ensure zero dropped connections.
- **Live Jitter Diagnostics:** Real-time delay variation calculation according to RFC 3550 standard (`J = J + (|D(i-1, i)| - J) / 16.0`) measuring continuous packet round-trip time (RTT), min/avg/max latencies, packet loss percentage, and five-level quality rating (`EXCELLENT`, `VERY GOOD`, `GOOD`, `MODERATE`, `POOR`).
- **Packet RTT Distribution Histogram:** Five-tier latency distribution visualization in Tab 3 ("SPEED TEST & LIVE TRAFFIC") featuring live sample counts and percentage bars across `< 5 ms` (Ultra-Fast / LAN), `5 - 15 ms` (Optimal Wi-Fi), `15 - 30 ms` (Standard Broadband), `30 - 60 ms` (Moderate Latency), and `> 60 ms` (Elevated / Bufferbloat).
- **Client Steering & SNR Telemetry:** Surfaced live client SNR estimates and band-steering guidance status tags directly within the Hotspot connected devices table.
- **Automated Self-Check Verification:** Added regression test assertions verifying RFC 3550 delay variation calculations, histogram bin allocations, and band-steering decision thresholds.

### Changed
- Promoted project release to `v1.7.4` across the main window title bar (`WiFi Analyzer & Hotspot Pro (v1.7.4)`), companion mini-window, top sidebar branding badges, application manifest, and assembly metadata.

---

## [v1.7.3] - 2026-11-26

### Changed
- Promoted project release to `v1.7.3` with synchronized version display across the OS window title bar, companion mini-window title, top sidebar branding badge, application manifest, and assembly metadata.
- Automated self-check test suite validated to assert `v1.7.3` version consistency.

---

## [v1.7.2] - 2026-11-26

### Added
- Window header version code: surfaced `(v1.7.2)` prominently in the OS Window Title bar across both the primary dashboard (`MainWindow`) and the companion mini-window (`SecureConnectWindow`).
- App branding version badge: updated sidebar top header and collapsed icon tooltips to explicitly display `v1.7.2` on window open.
- Exposed `AppVersionString`, `AppVersion`, and dynamic `WindowTitle` on `MainViewModel` with an automated self-check consistency assertion.

---

## [v1.7.1] - 2026-11-26

### Fixed
- Zero-latency DNS cache hit telemetry precision: clamped hits so `CacheHits <= TotalQueries` is strictly enforced under high-concurrency client bursts.
- Exported and asserted distinct DNS cache key generation between plain queries and EDNS0 queries with empty OPT records, eliminating key collision and cache cross-contamination.

### Added
- Seamless Mesh Roaming Transition Telemetry: automatically detects when a connected client roams between BSSID access points on the same mesh SSID, logging the handover with previous/new BSSID, channel, band, and signal strength to the event timeline and live Hotspot status ribbon.
- Self-Check regression test suite asserting EDNS0 vs plain query key differentiation (`:edns=0:do=0` vs `:edns=1&v=0:do=1`).

---

## [v1.7.0] - 2026-11-25

### Added
- Wi-Fi 6E & Wi-Fi 7 (6 GHz Band) Spectrum Visualization: full channel grid (channels 1–233, 5.925–7.125 GHz) on `SpectrumCanvas`, up to 320 MHz channel width curve spans, Preferred Scanning Channels (PSC: 5, 21, ..., 229 with `★`), and Analyzer tab `6 GHz (6E/7)` filter button.
- 6 GHz RF Channel Analysis & Star Ratings: dedicated 6 GHz rating grid evaluating co-channel and wide channel overlap penalties, with automatic PSC cleanest channel recommendations.
- Station-to-Station Guest Isolation for Mobile Hotspot: client-to-client firewall isolation blocking peer-to-peer traffic across the `192.168.137.2-192.168.137.254` ICS range via Windows Defender Firewall (`Hotspot_Guest_Isolation_In` / `Hotspot_Guest_Isolation_Out`), while preserving gateway (`192.168.137.1`), DNS, DHCP, and WAN access.
- UI control for Guest Isolation in Hotspot Settings overlay with persistent configuration in `AppSettingsModel` and atomic cleanup staging via `SystemRestoreService`.
- Self-check test cases covering 6 GHz channel-to-frequency mappings, PSC recognition, and Hotspot Guest Isolation state machine defaults.

---

## [v1.6.13] - 2026-11-20

### Fixed
- Secure Connect band labels: decode native PHY values instead of assuming 5 GHz from a non-empty PHY list, then override with real analyzer channel data (channel <= 14 = 2.4 GHz) when available.
- Secure Connect populates its network list instantly from the analyzer's cached scan and refreshes in the background on window open; the manual Refresh button still forces a native rescan.

### Changed
- No connection, throughput or QoS behavior changed; band/channel are display data only.

---

## [v1.6.12] - 2026-11-20

### Fixed
- Secure Connect available networks now show the connected badge and hide the Connect button for the SSID the system is already connected to; removes the misleading "Already connected" prompt on an unmarked row.

---

## [v1.6.11] - 2026-11-20

### Changed
- Hotspot control banner slimmed down: smaller fonts, padding and buttons; only state, uptime, power, gear and a compact status line remain.
- Broadcast channel/frequency and spectrum advice moved out of the banner into the ⚙ settings overlay, leaving the main column with clients, blocked devices and reset log only.

---

## [v1.6.10] - 2026-11-20

### Changed
- Hotspot tab: broadcast channel/frequency and spectrum advice moved into the centered control banner.
- Hotspot tab: Priority, Watchdog/Recovery and Low-Latency/Networking moved into the ⚙ settings overlay; the main page now shows only control and client data.
- Scrollbars app-wide restyled: slim 9 px track, rounded thumb, cyan on hover/drag.

---

## [v1.6.9] - 2026-11-20

### Changed
- Hotspot tab is now a single centered column: control banner (state, uptime, power, settings gear) on top, then clients, blocked devices and reset log, with advanced sections collapsed below.
- SSID / password / band-channel / QR / Save moved into a settings overlay opened by the banner's gear button; closes with ✕, backdrop click or the gear.
- Tables use fixed heights so the page scrolls once instead of squeezing a 360 px side column on small screens.

---

## [v1.6.8] - 2026-11-20

### Changed
- Hotspot page reorganized: core setup is a top manual Show/Hide panel; Priority, Watchdog, DHCP and low-latency settings are collapsed by default.
- Removed stale priority claims and moved long channel explanations into tooltips.

---

## [v1.6.7] - 2026-11-20

### Fixed
- `WLAN_AVAILABLE_NETWORK` now uses the exact SDK field order, so available networks display correct SSIDs instead of garbled names.
- WLAN reason codes are decoded with `WlanReasonCodeToString` in `wlan_debug.log`.
- Profile XML follows Microsoft's sample namespace and connection mode; a netsh add/delete fallback connects when native profile APIs reject it, leaving no saved profile behind.

---

## [v1.6.6] - 2026-11-20

### Added
- WLAN diagnostics log (`wlan_debug.log`) with API return codes and generated profile XML.
- One-time import of existing Windows saved Wi-Fi profiles into the app's DPAPI-encrypted store.
- WPA3SAE profiles now include `transitionMode`.

### Fixed
- Native WLAN struct widths (`WLAN_INTERFACE_INFO`, `WLAN_AVAILABLE_NETWORK`) were wrong, causing available networks to appear empty.
- Temporary-profile rejection now falls back to a per-user Windows profile that is deleted immediately after connecting, leaving no saved network behind.

---

## [v1.6.5] - 2026-11-20

### Fixed
- Temporary WLAN profile XML now uses the current `https://www.microsoft.com/networking/WLAN/profile/v1` schema namespace and `<autoSwitch>false</autoSwitch>`, preventing Windows from rejecting joins with "The network connection profile is corrupted".

---

## [v1.6.4] - 2026-11-20

### Added
- App-owned encrypted Secure Connect profile store (`secure_connect_profiles.json`) with DPAPI-protected passwords; Windows saved networks are never added, modified or deleted.
- `WlanDisconnect` before every join and native temporary-profile connections so the app does not remain attached to the previous SSID.

### Fixed
- Secure Connect network list now has a single owner and deduplicates by trimmed SSID, keeping the strongest BSSID; duplicate SSID names are gone.
- Profile saving now persists to the app store only after a verified successful join; Forget and password reveal use the app store.
- QR Reed–Solomon error-correction generator indexing and bottom-left format bit order were corrected; self-checks now cover both.

---

## [v1.6.3] - 2026-11-20

### Fixed
- QR codes are now scannable: corrected the second format-information copy, wrote the required dark module and version-7 information, and added an explicit error when the SSID/password payload exceeds capacity.
- Secure Connect connection joins now use native WLAN state for verification instead of localized netsh text, select the requested Wi-Fi adapter, report Win32 error details, and map WPA/WPA2/WPA3 algorithm values correctly.
- A secured network can no longer be joined with an empty password by creating an open profile.
- The window version label now shows the shipped version instead of v1.6.1.

---

## [v1.6.2] - 2026-11-19

### Added
- Dependency-free ISO/IEC 18004 Wi-Fi QR Code generator in Hotspot view with live preview, PNG export, and one-click clipboard copying.
- Wi-Fi site survey export in Analyzer tab supporting both CSV (RFC 4180 compliant) and indented JSON output formats.
- Cleartext security key reveal and one-click clipboard copy for saved Wi-Fi profiles in Secure Connect.
- Real-time client transfer rate computation and dedicated "LIVE RATE" throughput column in the Connected Devices table.
- Self-check test assertions for Wi-Fi QR escaping, matrix dimensions, and finder pattern verification.

---

## [v1.6.1] - 2026-11-19

### Fixed
- Removed hard-coded `IsSelected` values from DoH provider, captive-portal and proxy ComboBoxes so the UI always reflects the persisted setting.
- Added keyboard-focus highlighting to buttons, text boxes and password boxes in the main and Secure Connect windows.
- Button tooltips are now exposed as accessibility names for icon-only controls.

---

## [v1.6.0] - 2026-11-19

### Added
- Native WLAN API discovery for Secure Connect networks and saved profiles, with verified connection results.
- Reversible per-adapter Wi-Fi power-saving mode for Secure Connect, restored on OFF, exit, or startup after a crash.
- Adaptive keep-alive scheduler with jitter, exponential backoff, and a no-network skip path.
- Dependency-free `--selfcheck` startup flag covering speed parsing, backoff, DNS TTL extraction and PowerShell escaping.

### Changed
- Hotspot lifecycle operations share one semaphore; reconfiguring an active hotspot now restarts and verifies it.
- Keep-alive and reconnect probes are fully asynchronous through the shared ProcessRunner.
- Reconnect re-resolves the active adapter and verifies IP, gateway, DNS and internet reachability before reporting success.

### Fixed
- Operation statuses for block, unblock, pause, resume, QoS and priority now reflect actual OS results.
- Dual-speed input `100,20` no longer collapses into `10020` and applies a ~10 Gbps throttle.
- Comma-thousands input (`1,000/20`) still parses correctly.

---

## [v1.5.1] - 2026-11-18

### Fixed
- Removed `RealTime` process priority from child commands and the ICS service; network adapter resets and DHCP renews now always restore the adapter/lease when a watchdog operation is cancelled.
- Timed-out PowerShell processes are killed and reaped instead of continuing to change OS state after the app exits.
- Global power scheme/TCP settings are no longer changed by Secure Connect; ICS registry values, route metrics and NIC priority/VLAN settings are snapshotted and restored on stop, exit, or the next startup, even after a crash.
- QoS Packet Scheduler binding is scoped to the hotspot and upstream adapters only; restored DNS reply validation, TTL handling, and client/unblock cleanup after restarts.
- Removed the hardcoded hotspot password; passwords are masked in the UI, excluded from clipboard copies, and DPAPI never falls back to plaintext storage.
- Hardened netsh/PowerShell argument construction and IP/MAC validation; watchdog ticks are now serialized and the reset backoff applies to every trigger.

---

## [v1.5.0] - 2026-11-17

### Added
- **Secure Connect AnyConnect Wi-Fi Manager**: Integrated Wi-Fi manager with full-power operational mode, fast reconnect capability, and compact mini-window view.

---

## [v1.4.9] - 2026-11-17

### Added
- Native DWM dark title bar styling across Windows desktop builds.
- Active keep-alive settings persistence with a 1-second default heartbeat interval.
- Responsive layout adaptations for varied display resolutions.

---

## [v1.4.8] - 2026-11-16

### Added
- EDNS0 explicit keying and QoS re-entrant packet coalescing.
- Real-time Access Point (AP) credentials and band verification pipeline.

### Fixed
- Stabilized process shutdown and resource deallocation routines.

---

## [v1.4.7] - 2026-11-15

### Added
- DNS question splicing with 0x20 bit-case preservation.
- Dual-speed frame parser alternation with priority coalescing.

---

## [v1.4.6] - 2026-11-14

### Changed
- Enforced precedence 240 uplink clamp and keystroke QoS serialization.
- Bounded AP synchronization loop to decrease idle CPU usage and accelerate startup.
