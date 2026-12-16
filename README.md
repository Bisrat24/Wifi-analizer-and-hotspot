# 📡 WiFi Analyzer & Hotspot Pro (v1.14.2)

A native Windows desktop application with standalone executable (`.exe`) for analyzing Wi-Fi channels, bandwidth, signal strength, internet connection speed, connection stabilization with active keep-alive / auto-reconnect (Ethernet & Wi-Fi), creating/managing a custom Wi-Fi Mobile Hotspot, **Secure Connect** — an AnyConnect-style fast Wi-Fi manager with persistent native profiles and radio controls — and built-in **GitHub Release Checking & Auto-Update** support.

---

## 🔧 What's New in v1.14.2: Hotspot Beyond 8 Devices Actually Applies

- **The >8 device limit is now activated** (`HotspotService.ApplyWifiMaxPeers`, `PeerLimitIsPending`):
  - `icssvc` reads `WifiMaxPeers` **once, at service start**, and caches it. The previous code skipped the restart whenever the registry already held the requested value, so the registry could say 24 while Windows still enforced 8 — the app showed `–`/8 clients and refused the 9th device.
  - The app now compares the requested limit with the value the running service actually enforces (`NetworkOperatorTetheringManager.MaxClientCount`) and restarts `icssvc` before tethering starts whenever the two differ. Still skipped while a hotspot is live, so connected clients are never dropped.
  - Reports a clear message instead of a hazard when Windows refuses the current uplink (for example a USB-tethered RNDIS phone, which `CreateFromConnectionProfile` rejects with `0x80070490`).
  - Verified: stale registry (`16`) with desired `24` → registry written, `icssvc` bounced (~1.2 s), repeat call is a fast no-op. Self-check covers the decision logic.

---

## 🩹 What's New in v1.14.1: Hotspot Start Fix

- **Hotspot now starts when Windows has no readable saved access-point config** (`HotspotService.ConfigureAccessPointInProcessAsync`):
  - Previously the configure step called `GetCurrentAccessPointConfiguration()` and aborted on `E_FAIL`, so the app showed `⚠ Could not configure hotspot access point (...)` and never started the hotspot (the floating HUD kept the old Wi-Fi name because nothing changed).
  - The app now falls back to a fresh `NetworkOperatorTetheringAccessPointConfiguration` and writes the saved SSID / password / band, so a missing or unreadable OS config heals itself on the next start. The post-apply readback is also tolerant.
  - Verified end-to-end with the production service code: configure → start → `TetheringOperationalState.On` → stop → `Off`.

---

## ⚡ What's New in v1.14.0: Bigger Hotspots & Master QoS Switch

- **Hotspot Beyond 8 Devices (`HotspotService.ApplyWifiMaxPeers`, `WifiMaxPeers`):**
  - New **Max Connected Devices** selector (8 / 16 / 24 / 32) writes the Windows `icssvc` `WifiMaxPeers` value to lift the built-in 8-client Mobile Hotspot ceiling (clamped to 8–128).
  - `icssvc` is restarted only when no tethering session is live, so turning the limit up never drops connected clients; a change requested while the hotspot runs applies on the next start.
  - Honoured when sharing a Wi-Fi or Ethernet uplink; Windows ignores the value for cellular (SIM) sharing and stays at 8.
- **Master QoS On/Off (`HotspotPriorityService.EnableQos`, `Hotspot.IsHotspotQosEnabled`):**
  - New **QoS Traffic Shaping** switch. OFF deletes every app-created shaping/tagging policy (`Hotspot_QoS_*`, `Hotspot_Prio_*`, `Hotspot_Transit_*`, `Hotspot_Browser_*`, `Hotspot_PC_Bufferbloat_*`), skips per-client caps/priorities, and stops all DSCP/802.1p tagging for maximum throughput with many clients.
  - `Hotspot_Block_*` (device block / pause) is access control and always stays active; per-client QoS and priority controls are disabled while the switch is off.

---

## ⚡ What's New in v1.13.0: Floating Public IP & Link Speed HUD

- **Compact Network Info HUD (`NetworkInfoWindow.xaml`, `NetworkMonitorService.GetPublicIpAsync`):**
  - New draggable, always-on-top, borderless card with small-font labels showing the **public IPv4 address** (cached 5 minutes, 📋 copy, ↻ manual refresh, amber "Unavailable" when offline) and the **live negotiated link speed** (1 Gbps / 100 Mbps / 10 Mbps / Kbps with active Ethernet/Wi-Fi interface detail).
  - Link speed reuses the existing per-second `ConnectionStabilizerService.UpdateActiveLinkSpeed` tick, so there is no extra NIC polling; the public IP request is one tiny HTTPS call every 5 minutes.
  - Opens automatically at startup, from the new 🌐 header button, or via the tray menu; closing hides it (position kept for the session) and app exit closes it cleanly.

---

## ⚡ What's New in v1.12.0: Real Hotspot Usage Speeds, QoS Audit & Post-Wake/Restart Hardening

- **Real Per-Client Hotspot Usage Speeds (`HotspotTrafficMonitor`, `HotspotService`):**
  - Replaced even-split adapter approximations and inverted `BytesSent`/`BytesReceived` counters with a per-IP IPv4 packet monitor bound to the Hotspot gateway IP, showing true per-device download/upload speeds (`↓` / `↑`), idle vs active rates, and honest `~est.` fallback labels when needed.
- **Honest Hotspot QoS Verification & Cleanup (`HotspotService`):**
  - Fixed `NetQoS` rule cleanup filters (`IPDstPrefixMatchCondition` / `IPSrcPrefixMatchCondition`), verified Windows `ms_pacer` binding + Edition capabilities accurately (warning clearly on Windows Home / disabled `ms_pacer`), and flagged live transfers that exceed configured caps when bypassed by the OS.
- **Cold-Restart & Post-Sleep Wi-Fi Guards (`ConnectionStabilizerService`, `MainViewModel`):**
  - Added startup boot-time grace (`<120s` uptime), APIPA/missing-gateway DHCP wait gating before recovery, and single-shot post-wake saved-profile re-attach.

---

## ⚡ What's New in v1.11.3: Installer-Only Auto-Update & Reliable App Launch

- **Versioned Installer Auto-Upgrade (`AppUpdateService`, `WifiAnalyzerHotspot.iss`):**
  - Self-updates now download **only** `WifiAnalyzerHotspotSetup_<version>.exe` (~6.6 MB instead of 27.8 MB), verify PE + size + Git blob SHA-1 + `FileVersion`, exit the running instance cleanly, auto-run Setup silently (`/AUTOUPGRADE` or `/AUTOUPGRADEMINIMIZED`), and launch the upgraded app automatically via `[Run]` `shellexec` (with registry fallback verification).

---

## ⚡ What's New in v1.11.2: Release Rebuild

- Version bump and verified rebuild of [WifiAnalyzerHotspot.exe](WifiAnalyzerHotspot.exe) and [WifiAnalyzerHotspotSetup_1.11.2.exe](WifiAnalyzerHotspotSetup_1.11.2.exe).

---

## ⚡ What's New in v1.11.1: Installer Mutex Guard & Dynamic Mini-Window Version

- **Dynamic XAML Version Binding (`SecureConnectWindow.xaml`, `MainWindow.xaml`):**
  - Bound the Secure Connect mini-window title bar directly to `AppVersion` and synced all XAML `FallbackValue` labels to `v1.11.1`.
- **Installer Upgrade Guard & Dynamic Output (`installer/WifiAnalyzerHotspot.iss`, `build_installer.cmd`):**
  - Declared `AppMutex=WifiAnalyzerHotspot_SingleInstance_Mutex_Bisrat24` in Inno Setup so installs/uninstalls detect elevated running tray instances cleanly, and made `build_installer.cmd` parse `AppVersion` dynamically from `.iss`.

---

## ⚡ What's New in v1.11.0: Reliable Hotspot Startup & Real Installer

- **Hotspot Creation Timeout Fixes (`MainViewModel`, `HotspotService`):**
  - Configuration/DHCP failures now stop the start attempt immediately with the real error instead of starting tethering with unverified credentials.
  - Access-point configuration uses a 12-second limit, falls back to 2.4 GHz only for band failures, and reports distinct, actionable messages.
  - Bounded single retry with fresh WinRT tethering managers, so a stale `InTransition` state no longer causes false "Timed out starting" results; the 24/7 watchdog has a 30-second restart cooldown.
  - Shared command execution and lifecycle locks are now time-bounded so a hung OS call cannot wedge every later toggle.
- **Real Inno Setup Installer (`installer/WifiAnalyzerHotspot.iss`, `build_installer.cmd`):**
  - `WifiAnalyzerHotspotSetup_1.11.0.exe` installs the standalone app to `%LOCALAPPDATA%\Programs\WifiAnalyzerHotspot`, registers version 1.11.0 in Apps & Features, and provides Start Menu + uninstall shortcuts.
  - The writable install location preserves in-place self-updating. Build with `build_installer.cmd` (requires Inno Setup 6); `publish.cmd` keeps the proven single-file framework-dependent build (needs the .NET 9 runtime installed).
- **Version Alignment:** `1.11.0` across source, assembly, stale `app.manifest` (was 1.7.4.0), documentation and installer; self-checks assert manifest/installer alignment.

---

## ⚡ What's New in v1.10.2: Reliable Self-Update App Restart

- **Detached Updater & Mutex Hand-Off (`AppUpdateService`, `App`, `MainViewModel`):**
  - Released the single-instance mutex inside `ShutdownForUpdate()`, detached `apply_update.ps1` with `UseShellExecute = true`, added a 15-second force-exit guard for slow shutdowns, renamed the running executable cleanly via `.bak`, called `Unblock-File` + explicit `-WorkingDirectory` on launch, logged updates to `%LOCALAPPDATA%\WifiAnalyzerHotspot\updates\updater.log`, and guaranteed manual updates always restart visibly.

---

## ⚡ What's New in v1.10.1: Updater Proxy, Deferred Auto-Install & Tray Polish

- **Updater Proxy & Safety Hardening (`AppUpdateService`):**
  - Honored configured Manual/System HTTP proxies & credentials during GitHub update checks/downloads, probed install directory writeability before downloading, and tightened Git Trees checksum & publish-lag error reporting.
- **Tray Integration & Deferred Automatic Install (`MainViewModel`, `TrayIconManager`, `MainWindow.xaml`):**
  - Preserved minimized-to-tray visibility on self-update restarts, completed deferred automatic updates automatically once Hotspot/SpeedTest sessions become idle, added tray `"⬆ Check for Updates"` + balloon alerts, auto-scrolled Settings directly to **Section 5: Application Updates**, and switched button text to `"Restart & Install"` when verified & staged.

---

## ⚡ What's New in v1.10.0: Git Update Checker & Manual / Automatic Self-Updater

- **GitHub `origin/main` Update Checking (`AppUpdateService`):**
  - Checks `WifiAnalyzerHotspot.csproj` and extracts release notes directly from `CHANGELOG.md` on `origin/main` automatically at launch (optional), every 6 hours, or manually via **Settings → Application Updates** / top banner.
- **Manual or Automatic Update Modes:**
  - Choose between **Manual (Notify & Click to Update)** or **Automatic (Download & Install When Idle)** in Settings Modal Section 5, with a live progress bar, dismissible top update banner, and Sidebar `⬆ NEW` indicator.
- **Verified In-Place Replacement & Active-Hotspot Guard:**
  - Downloads `WifiAnalyzerHotspot.exe` over HTTPS and verifies Windows PE headers (`MZ`), `FileVersionInfo`, byte length, and exact Git blob SHA-1 via GitHub's Git Trees API before swapping binaries and relaunching.
  - Automatically defers auto-restart if Mobile Hotspot, Speed Test, or Secure Connect handovers are active so connected clients are never dropped mid-session.

---

## ⚡ What's New in v1.9.1: Sleep / Wake Wi-Fi Stabilization

- **Post-Sleep & Modern Standby Protection (`ConnectionStabilizerService`, `NativeWlanService`, `MainViewModel`):**
  - Added `PowerModeChanged` (`Suspend`/`Resume`) and sleep time-jump detection holding a **25-second post-wake grace window** across Active Reconnect, Keep-Alive, Smart Auto-Roaming, MicroPulse, and Hotspot Watchdog so adapters are never disabled/enabled mid-wake.
  - Filtered placeholder `TargetSsid` values (`"Not Connected"`, `"Disconnected*"`, `"No Wi-Fi Adapter"`), skipped NIC resets when Wi-Fi is radio-off, associating, or manually disconnected (`UserDisconnectedWifi`), and made Wi-Fi `Adapter Reset` attempt soft `WlanConnect` recovery before disabling/re-enabling the NIC.
  - Fixed `NativeWlanService.TryOpen` handle leaks on `interfaces=0`, added `3s` wake-readiness retry in `ConnectToProfileAsync` / `ConnectWithUserProfileAsync`, and non-disruptively reasserted `powercfg` PSP policy on wake.

---

## ⚡ What's New in v1.9.0: Zero-Reset Secure Connect Stabilization & Full Feature Parity

- **Root-Cause Fixes for Frequent Wi-Fi Enable/Disable Cycling:**
  - Replaced NDIS-resetting `Set-NetAdapterAdvancedProperty` calls in `SecureConnectService` with non-disruptive `powercfg` 802.11 PSP & conditional `Disable-NetAdapterPowerManagement`, awaited startup restore before applying power policy, and stopped deleting active Windows WLAN profiles mid-connection (`ConnectWithUserProfileAsync`).
  - Isolated Wi-Fi-only interface selection from Ethernet fallback names, serialized native WLAN operations (`_connectLock`), paused Connection Stabilizer NIC resets during Secure Connect / Smart Roam handovers, throttled active `WlanScan` while connected on Secure Connect, and kept `SavedProfiles` live signal/availability synchronized every scan.
- **Complete Secure Connect & Mini-Window Capabilities:**
  - Added live Wi-Fi radio/adapter state detection, a dedicated Wi-Fi Adapter selector, one-click **Turn Wi-Fi ON** radio control, explicit **Anti-PSP Full Power** and **Prefer 5 / 6 GHz** toggles, and real PHY link speeds (`Mbps`).
  - Added **Join Hidden / Manual SSID**, **Update Password (`✎`)** + wrong-key auto-prompt recovery, clean Enterprise (802.1X) handling, incremental Windows profile sync, inline **Portal Login** shortcut, Hotspot switch warning, and full Mini-Window Saved Profiles & Auto-Roaming controls.

---

## ⚡ What's New in v1.8.1: Dark Dropdown Color Contrast & Editable ComboBox Fix

- **High-Contrast Dark Dropdowns (`App.xaml`, `MainWindow.xaml`):**
  - Fixed all 16 dark-surface dropdowns that still rendered black `#000000` text by updating them to `#F8FAFC` light foregrounds and binding `TextElement.Foreground` explicitly inside `ComboBox` and `ComboBoxItem` templates (protecting `DataGrid` cell dropdowns from parent foreground inheritance).
  - Enhanced popup contrast (`#111522` menu surface, `#3B496B` border, `#253454` hover, `#133B52` + `#00E5FF` selected item, `#94A3B8` disabled state) and added `PART_EditableTextBox` support for editable dropdowns (`BufferbloatLineSpeed` and `KeepAliveTarget`).

---

## ⚡ What's New in v1.8.0: Deep Stability, WinRT Speed, Full-Stack Refinement & Accuracy

- **Security & State Hardening:**
  - Unmanaged DPAPI buffer scrubbing (`DpapiSecret`), XML `<keyMaterial>[REDACTED]</keyMaterial>` log masking, `.bak` backup rollback protection in `SecureConnectProfileStore`, snapshot-locked `SystemRestoreService`, and isolated modal `Clone`/`Copy`/`Reset` staging in `AppSettingsModel`.
  - Eliminated Settings save storms via `Stabilizer.PropertyChanged` allowlist gating, debounced saves, and duplicate XAML checkbox command cleanup.
- **RF Analyzer, Channel Bonding & Speed Test Precision:**
  - Full 20/40/80/160/320 MHz channel bonding overlap analysis on 5 GHz & 6 GHz, non-DFS SoftAP steering preference, DPI-aware `SpectrumCanvas` & `RssiTimelineCanvas`, and unified adapter IP/DNS/DHCP/Gateway telemetry.
  - Refined `SpeedTestService` (single fastest server ping/jitter, `≥10 MB` payloads, streaming upload progress), `SpeedGauge` dynamic up-to-1000 scaling, IPv4+IPv6 `NetworkMonitorService` (excluding virtual Hotspot/VPN adapters), and off-UI live jitter sampling with rolling 300-packet RTT histogram & Reset.
- **In-Process WinRT Hotspot, NetQoS & Zero-Latency DNS:**
  - Replaced heavy PowerShell Hotspot lifecycle calls with in-process WinRT `NetworkOperatorTetheringManager`, propagated dynamic `DetectOptimalIcsSubnet()` across NetQoS, Firewall Guest Isolation, DNS Cache, and ARP probing, and combined client QoS caps with 802.1p/DSCP priority tags cleanly.
  - Upgraded `QrCodeService` to QR Versions 1–10 with 8-mask penalty evaluation, hardened `HotspotDnsCacheService` (exclusive port 53, `TTL=0` skip, EDNS isolation), and added full registry/AutoTuning backup & restore to `LegacyAdapterBoosterService` & `TcpGamingOptimizer`.
- **Connection Stabilizer, Secure Connect & Polished Dark Tray UX:**
  - Added full `OWE` / `WPA-Personal` / `TKIP` / hidden `<nonBroadcast>` WLAN profile support, strength-before-distinct network dedupe, Saved Profiles & Auto-Roaming UI in `SecureConnectWindow`, and 2-sample dwell + success-gated cooldown in `CheckSmartAutoRoamingAsync`.
  - Wired Windows DoH (`netsh dns add encryption`), Proxy auth credentials, `MinimizeToTrayOnClose`, silent `--minimized` startup, cross-privilege `WM_SHOWME`, global dark `ComboBox` templates, frozen converter brushes, and tray Hotspot toggle/tooltip telemetry.

---

## ⚡ What's New in v1.7.9: Force Maximum Wi-Fi Power & Legacy Antenna Booster

- **Force Maximum Wi-Fi Power in Windows Engine:**
  - **Automated `powercfg` Wireless Power Policy:** Configures the Windows active power scheme (AC & DC) for Wireless Adapter Settings (`19cbb8fa-5279-450e-adf0-77a9b699e642` / `12bbebe6-58d6-4636-95bb-3217ef867c1a`) to index `0` (`Maximum Performance`), completely eliminating 802.11 Power Saving Polling (PSP) sleep states.
  - **Device Power Management Removal:** Runs `Disable-NetAdapterPowerManagement` across physical and virtual Wi-Fi adapters, unchecking "Allow the computer to turn off this device to save power" in Device Manager.
  - **USB Selective Suspend Bypass:** Sets `DisableSelectiveSuspend = 1` in driver hardware registry nodes to prevent USB Wi-Fi dongles from experiencing bus voltage drops or wattage throttling.
  - **Driver-Level 100% Transmit Power:** Scales driver transmit power to maximum legal output (`*TxPowerLevel = 100`, Intel `TransmitPower = 5`, Realtek `TxPower = 100`).
  - **Dedicated UI Card & Status Badges:** Adds a quick-toggle card and live `⚡ MAX POWER (100% Tx)` hero status badge in the Hotspot and Low-Latency panels.
- **Legacy Wi-Fi Hardware Accelerator (`LegacyAdapterBoosterService`):**
  - **Hardware LSO & RSC Offload Bypass:** Disables broken hardware Large Send Offload (`Disable-NetAdapterLso`) and Receive Segment Coalescing (`Disable-NetAdapterRsc`), routing packet segmentation to the multi-core host CPU to prevent on-chip FIFO queue drops on older USB dongles.
  - **Short Guard Interval (`ShortGI`):** Enables 400ns Short Guard Interval for an instant +11% PHY data rate boost on 802.11n radios.
  - **SharedAccess MTU Clamping:** Clamps SoftAP MTU to 1472 bytes to eliminate Path MTU black-hole packet drops and fragmentation over NAT.
  - **SISO Bufferbloat Sizing:** Sets TCP window autotuning level to `restricted` to keep adapter queues lean and prevent ping spikes under client load.
- **Desktop Chassis RF Shadowing Alert:**
  - Real-time client signal diagnostics: alerts users when connected clients experience degraded SNR (<45%) due to metal desktop PC case RF shielding, recommending a 1-meter USB extension cable for a 5x–10x speed boost.
- **Version Alignment & Automated Self-Check:** Window title bars and headers display `(v1.7.9)` upon opening with complete startup self-check assertion coverage.

---

## ⚡ What's New in v1.7.8: Configurable Scan Cadence, WPA3/OWE & Smart Auto-Roaming

- **Configurable Scan Cadence Presets & Battery-Aware Polling:**
  - **Toolbar Cadence Preset Selector:** Choose between `2s (Ultra-Fast)`, `4s (Balanced • Recommended)`, `10s (Power-Saver)`, and `Manual Only` directly from the top header toolbar.
  - **Integrated Win32 Battery Saver Fallback:** Uses `GetSystemPowerStatus` to detect when running on DC battery power with remaining charge under 25%. Automatically throttles high-frequency scanning to 10 seconds to conserve battery life and illuminates a prominent `⚡ Power-Saver` indicator badge.
  - **Cross-Tab Cadence Scaling:** Polling intervals gracefully step down on background utility tabs to eliminate redundant netsh process spawns and disk I/O thrashing.
- **Next-Gen Security Classification (WPA3-SAE, WPA3-Ent, OWE):**
  - Upgraded native WLAN API authentication mapping for modern 802.11 security algorithms: `WPA3-Personal (SAE)`, `WPA3-Enterprise`, `Enhanced Open (OWE)`, and `WPA2/WPA3 Transition`.
  - Intuitive visual security badges across Spectrum Analyzer and Secure Connect tabs: `🛡️ WPA3`, `🌐 OWE`, `🔄 WPA2/WPA3`, `🔒 WPA2`, and `🔓 Open`.
- **Smart Auto-Roaming & Strongest-Network Handover with Threshold Preferences:**
  - Autonomous handover engine that continuously monitors link quality and triggers rapid (<800ms) re-association to stronger saved networks when signal drops below your target.
  - **Configurable Trigger Signal Thresholds:** `25% (Weak Link Only)`, `35% (Balanced • Recommended)`, and `50% (Proactive Roaming)`.
  - **Configurable Hysteresis Delta Advantage:** Requires candidates to have `+15% (Aggressive)`, `+20% (Balanced)`, or `+30% (Anti-Flapping)` higher signal before roaming.
  - **Anti-Flapping Cooldown Guard:** 30-second cooldown prevents ping-pong flapping along access point coverage boundaries.
  - **Full Timeline & Mini-Window Feedback:** Live roaming transition updates recorded with signal differentials in both the main window and companion mini-window.
- **Version Alignment & Automated Self-Check:** Window title bars and headers display `(v1.7.8)` upon opening with complete startup self-check assertion coverage.

---

## ⚡ What's New in v1.7.7: Real-Time Available Networks Auto-Refresh Engine

- **Real-Time Available Networks Auto-Refresh Engine:** Continuously checks and refreshes all surrounding Wi-Fi networks in real time:
  - **Smooth In-Place Reconciliation:** Networks update live in both the main window and Secure Connect companion mini-window without resetting scroll position, interrupting password entry, or flickering.
  - **Active 4-Second Airwave Probing (`WlanScan`):** Regularly triggers native WLAN 802.11 probe frames so new access points, guest networks, and mobile hotspots appear immediately.
  - **Auto-Refresh Controls & Live Telemetry:** Features toggleable `Auto (4s)` checkboxes and live `Updated: HH:mm:ss` timestamps directly on the network toolbars.
  - **Cross-Tab Cadence Optimization:** Keeps the 4-second refresh active when on Analyzer or Secure Connect tabs and whenever the companion mini-window is open.
- **Version Alignment & Automated Self-Check:** Window title bars and headers display `(v1.7.7)` upon opening with complete startup self-check assertion coverage.

---

## ⚡ What's New in v1.7.6: 24/7 Always-On Never-Stop Hotspot Engine

- **24/7 Always-On Never-Stop Hotspot Engine:** Guarantees the Mobile Hotspot runs continuously without ever stopping or timing out when 0 devices are connected, keeping it broadcasting overnight and ready for the next day:
  - **Windows Registry Idle Timeout Elimination:** Completely disables Windows native 5-minute auto-turn-off by writing `PeerlessTimeoutEnabled = 0`, `PeerlessTimeout = 120`, and `PublicConnectionTimeout = 1440` in `HKLM:\SYSTEM\CurrentControlSet\Services\icssvc\Settings` and `SharedAccess\Parameters`.
  - **Win32 Away Mode & System Wake Lock:** Calls `SetThreadExecutionState` (`ES_CONTINUOUS | ES_SYSTEM_REQUIRED | ES_AWAYMODE_REQUIRED`) to keep the CPU, network stack, and Wi-Fi radio fully powered even when the laptop screen turns off or the system is unattended.
  - **Wi-Fi Adapter Power Management Disabled:** Automatically executes `Disable-NetAdapterPowerManagement` to prevent driver selective suspend.
  - **Anti-Idle Heartbeat Keep-Alive Pulse:** Sends lightweight UDP keep-alive packets every 30 seconds to the SoftAP gateway whenever 0 clients are connected, resetting adapter inactivity counters.
  - **Autonomous Watchdog Auto-Restart:** If an external OS event stops the hotspot, the watchdog detects it within 2 seconds and immediately reactivates it, while respecting manual stops by the user.
  - **24/7 UI Card & Header Badge:** Displays a live green `24/7 ALWAYS-ON` badge in the Hotspot control header and provides a dedicated settings card in the Watchdog panel.
- **Version Alignment & Automated Self-Check:** Window title bars and headers display `(v1.7.6)` upon opening with complete startup self-check assertion coverage.

---

## ⚡ What's New in v1.7.5: Hotspot Single-Radio Band Conflict Resolver & DHCP Reliability

- **Single-Radio Hardware Concurrency Conflict Resolver:** Resolves the root cause of intermittent connection failures and hidden SSIDs:
  - **Single-Channel Concurrency (SCC) Enforcement:** On single-radio Wi-Fi chipsets (Intel AX200/AX201/AX210/AX211, Killer, Realtek, Qualcomm), connecting to a 5 GHz network while running a 2.4 GHz hotspot forces Multi-Channel Concurrency (MCC) time-slicing, causing dropped beacons (SSID not visible) and dropped WPA/DHCP handshakes. The app now accurately categorizes channels and synchronizes the SoftAP to the exact uplink frequency for 0% packet loss.
  - **Deterministic Band Mapping:** Hardened Tethering band resolution (`ResolveTetheringBandEnum`) so selecting synchronized 5 GHz channels locks Windows SoftAP to `FiveGigahertz`.
  - **Hardware Band Conflict Alert & ⚡ One-Click Auto-Fix:** Prominent amber banner warns users before starting hotspot in cross-band MCC mode, with a one-click button to synchronize bands.
  - **Pre-Flight Auto-Guard:** `ToggleHotspotAsync()` automatically synchronizes band selection on startup if an MCC conflict is detected.
- **Regulatory 5 GHz DFS Radar Channel Detection:** Alerts when connected to radar frequencies (Channels 52–144) where Windows SoftAP is legally forbidden from broadcasting beacons.
- **Windows ICS DHCP Subnet Collision Prevention:** Dynamically shifts DHCP server scope to `192.168.173.1` if the upstream network uses `192.168.137.x`.
- **Firewall & Routing Verification:** Adds firewall exceptions for UDP 67/68 (DHCP) and UDP 53 (DNS) and enables IPv4 kernel routing (`IPEnableRouter = 1`).
- **Truthful Live Channel Diagnostics:** Hotspot card queries the live virtual adapter via `DetectVirtualHotspotChannel()` to report real physical channels and explicit SCC vs MCC states.
- **Version Alignment & Automated Self-Check:** Window title bars and headers display `(v1.7.5)` upon opening with complete startup self-check assertion coverage.

---

## ⚡ What's New in v1.7.4: Automated Band-Steering Policy & Live Jitter Diagnostics

- **Automated Band-Steering Policy Enforcement:** Actively guides dual-band clients to 5 GHz / 6 GHz based on live SNR thresholds (50% Aggressive, 60% Balanced, 70% Conservative) with dynamic fallback to 2.4 GHz when clients are distant or SNR drops below 45% to prevent packet drops and disconnection.
- **Live Jitter Diagnostics (RFC 3550):** Continuous packet delay variation monitoring using the RFC 3550 algorithm, showing live latency (RTT), min/avg/max latencies, packet loss percentage, and color-coded network quality ratings.
- **Packet RTT Distribution Histogram:** Real-time 5-tier latency distribution histogram in the Live Network Traffic tab (`< 5 ms`, `5 - 15 ms`, `15 - 30 ms`, `30 - 60 ms`, `> 60 ms`) displaying live packet counts and percentage bars.
- **Connected Client Steering & SNR Telemetry:** Real-time SNR and steering state indicators added directly to the Hotspot client list.
- **Version Alignment & Automated Self-Check:** Window title bars and headers display `(v1.7.4)` upon opening with complete startup self-check assertion coverage.

---

## ⚡ What's New in v1.7.3: Version Alignment & Title Bar Polish

- **Unified v1.7.3 Version Codes:** Synchronized `(v1.7.3)` across the primary window title bar, companion mini-window, sidebar branding header, assembly metadata, and manifest.
- **Automated Self-Check Verification:** Startup assertion suite validates runtime version code consistency.

---

## ⚡ What's New in v1.7.2: Window Title Version Code & Branding Alignment

- **Window Title Bar Version Code:** Displays `(v1.7.2)` in the OS title bar of both the main application window and the Secure Connect companion mini-window upon opening.
- **Top Header & Sidebar Branding:** Aligned top sidebar branding badge to `v1.7.2` with matching hover tooltips.
- **ViewModel Dynamic Binding:** Added `AppVersionString`, `AppVersion`, and `WindowTitle` properties with automated self-check test validation.

---

## ⚡ What's New in v1.7.1: Mesh Roaming Telemetry & DNS Precision

- **Seamless Mesh Roaming Handover Detection:** Automatically detects and reports client handovers between BSSID nodes on the same mesh SSID (e.g. AiMesh, Orbi, Deco, UniFi), recording transition events with channel, band, signal, and BSSID into the Hotspot status ribbon and event timeline.
- **DNS Cache Concurrency Precision:** Enforces strictly monotonic bounded hit rate telemetry under concurrent bursts; guarantees query isolation between standard and EDNS0 requests.
- **Automated Regression Self-Checks:** Validates distinct EDNS cache key generation and bounded telemetry invariants at startup.

---

## ⚡ What's New in v1.7.0: Wi-Fi 6E / Wi-Fi 7 Spectrum & Hotspot Guest Isolation

- **Wi-Fi 6E & Wi-Fi 7 (6 GHz Band) Spectrum Canvas:** Channel grid for channels 1–233 (5.925–7.125 GHz), 80/160/320 MHz channel width support, Preferred Scanning Channels (PSC: 5, 21, ..., 229 with `★`), and dedicated `6 GHz (6E/7)` toolbar filter button.
- **6 GHz Channel Congestion & Ratings:** RF rating engine analyzing 6 GHz spectrum with co-channel and wide-channel overlap penalties and PSC prioritization.
- **Station-to-Station Guest Isolation:** Mobile Hotspot client-to-client isolation blocking peer-to-peer snooping across `192.168.137.2-192.168.137.254` while preserving gateway (`192.168.137.1`), DNS, DHCP, and internet forwarding. Toggleable in Hotspot Settings overlay with persistent state and `SystemRestoreService` crash recovery.
- **Self-Check Test Expansion:** Integrated automated validation for 6 GHz frequency calculations, PSC discovery, and isolation state defaults.

---

## 🔧 What's New in v1.6.13: Secure Connect Band & Speed

- Correct band labels: native PHY values are decoded properly, and analyzer channel data overrides them, so 2.4 GHz networks are no longer shown as 5 GHz.
- Secure Connect loads instantly from the analyzer's cached scan; opening the mini window refreshes in the background. Manual Refresh still forces a fresh native scan.
- No connection or speed behavior changed — these are display/data fixes only.

---

## 🔧 What's New in v1.6.12: Secure Connect "Already Connected" Fix

- Available networks now show the connected badge and hide the Connect button when they match the system's active Wi-Fi SSID.
- Fixes the misleading "Already connected" message appearing on networks that did not indicate a connected state.

---

## 🎨 What's New in v1.6.11: Slimmer Control Banner

- Control banner is shorter: one compact row of state / uptime / power / ⚙ plus a small status line.
- Broadcast channel/frequency and spectrum advice moved into the ⚙ settings overlay; the main scroll column now holds only clients, blocked devices and the reset log.
- Overlay stays focused on setup: SSID, password, band/channel, broadcast info, spectrum advice, QR and Save/Copy.

---

## 🎨 What's New in v1.6.10: All-In-One Banner & Gear Settings

- Broadcast channel/frequency and spectrum advice became part of the centered control banner.
- Priority, Watchdog/Recovery and Low-Latency/Networking moved into the ⚙ settings overlay, keeping the main page to control + client data only.
- Scrollbars are now slim, rounded and cyan-on-hover throughout the app; the page has one vertical scroll with no horizontal drift.

---

## 🎨 What's New in v1.6.9: Centered Hotspot Banner & Settings Overlay

- Hotspot control is a centered banner with the power button, live state, uptime and status message.
- SSID, password, band/channel, QR code and Save/Copy live in a settings overlay opened by a single ⚙ button.
- Hotspot page is one vertical column (clients, blocked devices, reset log) so it fits small laptop screens at the 720×480 minimum.

---

## 🎨 What's New in v1.6.8: Hotspot Page Declutter

- Hotspot setup (SSID, password, band/channel, QR and config actions) is now a collapsible panel at the top with a manual Show/Hide toggle.
- Priority, Watchdog/Recovery, DHCP and Low-Latency/Networking settings are collapsed by default, so the page opens compact.
- Stale priority claims were removed and long channel explanations moved into tooltips.

---

## 🔧 What's New in v1.6.7: Native Struct & Profile Fix

- Corrected `WLAN_AVAILABLE_NETWORK` to the exact SDK layout so available SSIDs display proper names.
- Decoded WLAN reason codes (e.g. `524290` = profile missing) in the diagnostics log.
- Restored the Microsoft sample profile XML namespace and added a netsh add/delete fallback that leaves no saved Windows profile.

---

## 🔧 What's New in v1.6.6: Wi-Fi Scan & Profile Diagnostics

- Fixed native WLAN struct widths so available networks are enumerated correctly.
- Added `wlan_debug.log` with WLAN API return codes and generated profile XML for diagnosing "profile corrupted" errors.
- WPA3 profiles now include `transitionMode`; if a temporary profile is rejected, the app creates a per-user profile, connects, then deletes it so nothing remains saved in Windows.
- Existing Windows saved networks are imported once into the app's encrypted store on first use.

---

## 🔧 What's New in v1.6.5: Profile Schema Fix

- Temporary WLAN profiles now use the current `https` schema namespace and `autoSwitch=false` as required by Windows, eliminating the "network connection profile is corrupted" error when joining a network.

---

## 🛡️ What's New in v1.6.4: Independent Secure Connect & QR Fix

- **Secure Connect is now independent of Windows saved networks**: joins use temporary WLAN profiles that Windows does not persist, with an app-owned DPAPI-encrypted profile store for Fast Connect, Forget and password reveal. Windows saved networks are left untouched.
- Switching networks now disconnects the current one first and verifies the new SSID natively, so it no longer stays on the previous Wi-Fi.
- Fixed duplicate SSID names by giving the Secure Connect list a single owner and deduplicating by SSID (strongest BSSID kept).
- Fixed QR codes again: corrected Reed–Solomon error correction and bottom-left format bit order; added self-checks for both.
- See [CHANGELOG.md](CHANGELOG.md) for details.

---

## 🔧 What's New in v1.6.3: QR & Secure Connect Fixes

- Fixed Wi-Fi QR codes so phone cameras can scan them: corrected the format-information copies, added version-7 information, and added a clear message when credentials are too long.
- Fixed Secure Connect joins: native WLAN verification replaces locale-dependent netsh parsing, the correct Wi-Fi adapter is used, WPA3 security types map correctly, and an empty key on a secured network is rejected up front.
- The window version label now matches the shipped version.

---

## 📱 What's New in v1.6.2: Wi-Fi QR Code, Survey Export & Live Throughput

- **📱 Dependency-Free Wi-Fi QR Code Generator**: Generates ISO/IEC 18004 compliant QR codes directly in the Hotspot panel. Phones and tablets can scan with camera or Google Lens to connect instantly. Includes high-resolution preview, 1-click clipboard image copy, and PNG file export.
- **💾 Wi-Fi Site Survey Export**: Export scanned network inventories directly from the Analyzer tab toolbar to CSV (RFC 4180 compliant) or formatted JSON with timestamps, channel widths, and BSSIDs.
- **🔑 Saved Wi-Fi Password Extraction**: View and copy cleartext passwords for saved Wi-Fi profiles in Secure Connect with 1-click clipboard integration.
- **⚡ Live Client Transfer Rates**: Added real-time per-second transfer rate tracking and a dedicated "LIVE RATE" throughput column in the Connected Devices table.
- **🧪 Extended Self-Checks**: Added automated tests for QR payload escaping, QR matrix dimensions, and finder pattern integrity.

---

## 🎨 What's New in v1.6.1: UI Polish

- Removed hard-coded combo selections that could display a value the settings model never saved.
- Added visible keyboard-focus states to buttons, text boxes and password boxes in both windows.
- Icon-only buttons now expose their tooltips as accessibility names.
- See [CHANGELOG.md](CHANGELOG.md) for details.

---

## 🚀 What's New in v1.6.0: Better Hotspot, Secure Connect & Active Keep-Alive

- **Hotspot**: lifecycle operations are serialized; reconfiguring while active now restarts and verifies the hotspot instead of leaving it off. Operation statuses only report success after OS read-back verification, and dual-speed input such as `100,20` parses correctly.
- **Secure Connect**: native WLAN API discovery replaces localized netsh scraping for networks and saved profiles; connections are verified against the actual SSID. Per-adapter Wi-Fi power saving can be engaged with a staged rollback that is restored on OFF/exit.
- **Active Keep-Alive**: adaptive scheduling with jitter and failure backoff, skipped pulses when no network is present, non-blocking probes and a re-resolved adapter with full link verification before reporting recovery.
- **Validation**: dependency-free `--selfcheck` covers parsing, timing, DNS TTL and escaping. See [CHANGELOG.md](CHANGELOG.md).

---

## 🛡️ What's New in v1.5.1: Safety & Reliability Update

- Removed `RealTime` priority from child processes and the ICS service; adapter/DHCP recovery is now restored even when cancelled.
- Global power/TCP overrides are gone. ICS, route-metric and NIC priority/VLAN changes are snapshotted and restored on stop, exit, or startup after a crash.
- Hardened credentials (no published default password, masked password fields, no plaintext fallback), command arguments, DNS reply validation and the hotspot watchdog.
- See [CHANGELOG.md](CHANGELOG.md) for the full list.

---

## ⚡ What's New in v1.5.0: Secure Connect (AnyConnect Wi-Fi Manager)

- **🛡️ Dedicated Sidebar Navigation Tab (Tab 7)**:
  - Added **Secure Connect** to the main sidebar with a custom violet/cyan AnyConnect shield badge.
  - Full dashboard featuring active connection stats, responsive 2-column available network picker and saved profiles manager, and inline password authentication.
- **⚡ Master ON/OFF Switch (Zero Feature Limitation)**:
  - Positioned prominently at the top of the interface and mini window.
  - When **OFF**, Secure Connect runs in pure **passive mode**: it places zero restrictions, limits, or overrides on other application subsystems. Hotspot, Connection Stabilizer, Wi-Fi Analyzer, and NetQoS policies operate completely untouched.
- **🚀 Full Power Mode (Keep-Alive Pulse)**:
  - Runs a lightweight micro-pulse keep-alive that prevents the 802.11 radio from falling into high-latency D2/D3 power-saving sleep states.
  - Windows power schemes and TCP auto-tuning are deliberately **not** modified: they are machine-wide and cannot be reliably restored when the feature is switched off. Turning Secure Connect OFF now truly leaves the rest of the system untouched.
- **⚡ Saved Network Fast Connection (<1 Second)**:
  - Direct native profile re-authentication via Windows WLAN API without waiting for slow Windows discovery sweeps.
  - Connects to saved home, office, and campus networks in under 1 second.
  - Includes a 1-click "Forget Profile" button to safely clean up obsolete networks from Windows.
- **🪟 AnyConnect Compact Companion Mini Window**:
  - A lightweight floating window (`SecureConnectWindow.xaml`) modeled after AnyConnect for fast, distraction-free Wi-Fi management.
  - Accessible via:
    - **Header Bar Button**: Quick-launch `⚡` icon button right next to the Settings gear.
    - **Sidebar Tab**: "AnyConnect Mini Window" button inside Tab 7.
    - **System Tray**: Right-click menu ➔ `⚡ Secure Connect (AnyConnect Mini)`.
  - Native Windows 11/10 DWM dark title bar matching `#0C0E14` (zero white caption flash).
  - Pin-on-top toggle (`📌 Pin / Unpin`), real-time signal strength, link speed, inline password expander, and 1-click connect.

---

## 🚀 Quick Launch & Performance

You can run the app immediately by double-clicking:
- **`WifiAnalyzerHotspotSetup_1.14.1.exe`** (one-click installer: Start Menu shortcut + Apps & Features entry, installed under `%LOCALAPPDATA%\Programs\WifiAnalyzerHotspot`)
- **`WifiAnalyzerHotspot.exe`** (located right in the root directory: `c:\Users\Bisrat\Documents\APPS\Wifi analizer and hotspot\WifiAnalyzerHotspot.exe`)
- Or **`Launch.bat`** (instant zero-delay launch with native ADS Mark-of-the-Web check)
- Or build/publish anytime with **`publish.cmd`** (one-click single-file win-x64 ReadyToRun compilation to `dist\` with polled graceful shutdown and error-checked staging)

### 🎨 Native Dark Theme Title Bar Matching App Display (v1.4.9)
- **Seamless Dark Top Bar**: Eliminates Windows' default white non-client title bar by engaging Desktop Window Manager (DWM) immersive dark mode (`DWMWA_USE_IMMERSIVE_DARK_MODE` 20/19) and custom caption coloring (`DWMWA_CAPTION_COLOR = 0x00140E0C`, `DWMWA_TEXT_COLOR = 0x00F0E8E2`, `DWMWA_BORDER_COLOR = 0x0038251F`).
- **Zero White Flash**: Applied during `OnSourceInitialized` as soon as the HWND is created, rendering the title bar, caption buttons, and border in `#0C0E14` from the very first frame.

### ⚡ Active Keep-Alive Settings Persistence & 1-Second Default (v1.4.9)
- **Settings Persistence**: The Active Keep-Alive settings (Pulse Interval, Target Server, Probe Protocol, and Log Limits) now cleanly synchronize with `settings.json`. Fixed ComboBoxItem selection binding mismatches and hardcoded template overrides so user preferences are remembered across reboots and window re-openings.
- **1-Second High-Intensity Default**: Defaults to **1 second (High Intensity - Gaming/Streaming)** for maximum link stability, keeping Wi-Fi power-save sleep awake and preventing NAT table timeouts.

### 🖥️ Universal Screen Size Responsiveness (v1.4.9)
- **Adaptive Layout**: Supports 1366x768 laptop screens, 1280x720 viewports, high display scaling (125%, 150%, 175%), and multi-monitor setups without clipping or off-screen controls.
- **Usable Work Area Adaptation**: Automatically fits window dimensions within `SystemParameters.WorkArea` with minimum bounds (`MinHeight=480`, `MinWidth=720`), centering comfortably on any display.
- **Scrollable & Flexible Content**:
  - Main tab containers (Speed Test, Mobile Hotspot right column, Sidebar navigation, and Settings dialog) now feature smooth auto-scrolling (`VerticalScrollBarVisibility="Auto"`), preventing squeezed or compressed controls.
  - Spectrum curves and networks list in Tab 1 use proportional flexible row sizing (`1.1*` / `1*`) with minimum constraints, ensuring both the graph and table remain simultaneously visible on compact screens.
  - Settings modal dynamically adapts (`MaxWidth=820`, `Margin=16,20`) to prevent modal clipping or overflow on compact laptop displays.

### ⚡ Instant Startup (Ahead-of-Time Native ReadyToRun)
- Built with **Ahead-Of-Time (ReadyToRun) native x64 machine code compilation** enabled.
- Eliminates JIT compilation delay, cutting cold startup latency to sub-second on any PC (even low-power laptops or mechanical drives).
- Asynchronous, non-blocking milestone logging (`%LOCALAPPDATA%\WifiAnalyzerHotspot\startup.log`) tracks `OnStartup`, `InitializeComponent`, `Loaded`, exact `ContentRendered` (First Frame Paint), background dispatcher idle ticks, and graceful exit with zero UI disk I/O.

### 🛡️ Why Windows Shows a Warning on a New PC & 1-Click Fix
When transferring or downloading the `.exe` to another PC, Windows adds an NTFS security tag (**Mark of the Web / Zone.Identifier**):
1. **The SmartScreen Blue Banner ("Windows protected your PC")**:
   - Because the app is open-source and not signed with a commercial CA certificate, Windows Defender SmartScreen halts startup to query Microsoft cloud servers over the internet.
   - On slow connections, this network query can cause a 5–15 second freeze before displaying the warning.
2. **How to Permanently Unblock in 2 Seconds**:
   - **Method A**: Double-click **`Launch.bat`** (checks the alternate data stream instantly and unblocks with zero recurring delay).
   - **Method B**: Right-click **`WifiAnalyzerHotspot.exe`** ➔ **Properties** ➔ at the bottom, check **☑ Unblock** ➔ click **Apply** / **OK**.
   - **Method C**: Run PowerShell: `Unblock-File -Path .\WifiAnalyzerHotspot.exe`
   *(Once unblocked, Windows SmartScreen will never scan or prompt for this file again on that PC).*

---

## ✨ Key Features (v1.4.9)

### 🚀 Low-Latency, Gaming & Hotspot Performance Engine (v1.4.8)
- **🛡️ Anti-Bufferbloat Dynamic Queue Clamping (Precedence 120 & Uplink Shaping)**:
  - Dynamically clamps bulk traffic to **90% of line speed** via Windows NetQoS kernel queues to defeat bufferbloat and maintain single-digit ping spikes under heavy uploads.
  - **Precedence 120 NetQoS Priority**: `Hotspot_PC_Bufferbloat_Up` sits at precedence 120: below default transit (128) so hotspot clients keep their share, above desktop browsers (122), while per-device QoS caps (245) and block blackholes (255) still win (255 is highest).
  - **Target Selection & Transit Inheritance**: Configure queue clamping for **Hotspot Only** (`Hotspot_Transit_Up` / `Hotspot_Transit_Down`) OR **Entire PC Uplink (All Adapters)** (`Hotspot_PC_Bufferbloat_Up`). When Entire PC Uplink is selected, transit policies also inherit the uplink clamp so hotspot clients cannot bypass the connection ceiling.
  - **Automatic Settings Migration**: Transparently migrates legacy persisted target `"Entire PC (Ethernet / Wi-Fi)"` to `"Entire PC Uplink (All Adapters)"` on load.
  - **Re-entrant QoS Coalescing & Status Preservation**: QoS engage requests are coalesced with zero lost-wakeups; any request arriving during an active run triggers a clean follow-up pass while preserving user-facing status messages (such as Highest Priority engagement). Shutdown safely awaits active runs before policy cleanup.
  - **Robust Speed Parser**: Supports flexible text formats including dual-speed (`100/20`, `100 down, 20 up`, `down: 100, up: 20`), single-direction explicit speeds (`100 Mbps down`, `20 Mbps up`), thousands commas (`1,000/20`), and single speeds (`1 Gbps`, `75 Mbps`) with clear visual feedback when an unrecognized format is entered rather than silent fallbacks.
- **⚡ Zero-Latency Local & Corporate DNS Cache (50,000 Entries Capacity)**:
  - High-performance asynchronous UDP and TCP DNS caching forwarder bound to the hotspot interface (`192.168.137.1:53`), synchronized with the hotspot lifecycle.
  - **Question Splicing & 0x20 Casing Preservation**: On cache hits, the incoming query's exact question section bytes are spliced directly into the response header so strict resolvers validating 0x20 randomized casing receive matching replies.
  - **Explicit EDNS0, Version, DO, CD & ECS Scoped Keys**: Cache keys partition non-EDNS (`:edns=0`) from empty-OPT EDNS0 (`:edns=1&v=0`), DO=1 (DNSSEC OK), CD flags, and ECS option scopes, preventing DNSSEC validation errors or cross-subnet CDN poisoning. Malformed queries are safely bypassed without caching.
  - **RFC 6891 TC OPT Preservation**: Automatically enforces the client's advertised UDP buffer size, setting the TC (Truncation) bit while preserving the client's OPT record if cached records exceed payload capacity so clients cleanly fall back to TCP.
  - **Earliest-Expiry Sample Pruning**: When cache approaches capacity, expired records are purged first; if still full, a bounded sample is ordered by earliest expiration date to evict decaying records without sorting all 50,000 entries.
  - **True Token-Enforced Timeouts**: Socket I/O calls register cancellation directly to abort pending kernel receives in strictly 350ms (local) and 2000ms (Anycast), preventing dead corporate resolvers from stalling queries.
  - **Deterministic Split-Horizon Preservation**: Queries physical adapter DNS servers (corporate domain controllers, enterprise security agents on 127.0.0.1, or ISP routers) with a dedicated 350ms window. Respects local NoError (0) and NXDOMAIN (3) as authoritative, while corporate SERVFAIL (2) or REFUSED (5) automatically fall through to Anycast resolvers (1.1.1.1 / 8.8.8.8) to ensure external lookups never fail.
- **🔥 Bounded AP Sync & Credentials/Band Verification**:
  - Awaits WinRT async configuration and deterministically verifies Hotspot SSID, Band, and Passphrase application (handling OS-masked passphrases transparently) via bounded WinRT access point polling (`GetCurrentAccessPointConfiguration()`).
  - Aborts cleanly on timeout rather than attempting to start tethering with unverified credentials.
  - Automatically initializes DHCP scope (`OptimizeHotspotDhcpAsync`) on first launch and reconfiguration so clients always receive valid 192.168.137.x IP leases.
- **⚡ Host PC Zero-Jitter Engine (Gaming & Desktop TCP Tuning)**:
  - Eliminates delayed ACKs and Nagle buffering on host and upstream adapters for lag-free PC gaming, voice chat, and desktop network responsiveness:
    - `TcpAckFrequency = 1`: Disables delayed ACKs, sending ACK packets immediately without Windows' 200ms batch delay.
    - `TCPNoDelay = 1`: Disables the Nagle algorithm, pushing small 64-byte interactive gaming and VoIP packets onto the wire instantly.
    - `TcpDelAckTicks = 0`: Removes delayed ACK timer ticks in the kernel.
    - `ECNCapability = Enabled`: Enables Explicit Congestion Notification to avoid dropped-packet ping spikes.
  - TCP tuning is deferred by 3.5s during cold startup so UI rendering and controls appear instantaneously.
- **🎯 Smart Band Auto-Steering (Wi-Fi Analyzer Synergy)**:
  - Cross-analyzes real-time 2.4 GHz vs 5 GHz RF spectral congestion measured by the Wi-Fi Analyzer.
  - Recommendations are verified against real 5 GHz AP evidence and directly match options in the Hotspot Channel selector.
  - When the hotspot is active, auto-steering stages changes without restarting the hotspot unannounced, keeping connected clients online.
- **🕒 Persistent Join/Leave Timeline Event Log & CSV Export**:
  - Automatically records timestamped history of all client connections, disconnections, timed pauses, unpauses, and blocks in `%APPDATA%\WifiAnalyzerHotspot\hotspot_timeline.json`.
  - **Baseline Seeding**: Connects existing devices on startup without emitting false "Joined" event spam.
  - **Generation Guard**: Protects timeline saves against race conditions and out-of-order in-flight writes.
  - **Serialized Storage & CSV Hardening**: Writes are serialized through an async semaphore queue with formula injection protection (`=`, `+`, `-`, `@`).
- **⏸️ One-Click Timed Client Internet Pause (Single-Owner Auto-Resume)**:
  - Temporarily pause internet access for any client device for **15m**, **30m**, **1 hour**, or **2 hours**.
  - Uses Windows Kernel NetQoS (8 bps, Precedence 250) so the client remains associated to Wi-Fi without disconnect loops or DHCP lease churn.
  - **Single-Owner Auto-Resume**: Service-driven background watchdog automatically lifts the NetQoS clamp when the timer expires, while UI gracefully mirrors state and logs timeline events without duplicate executions.
  - Non-blocking stale policy eviction purges NetQoS rules when devices leave to prevent IP leaks to subsequent DHCP leases.
  - **Single-Owner Auto-Resume**: Service-driven background watchdog automatically lifts the NetQoS clamp when the timer expires, while UI gracefully mirrors state and logs timeline events without duplicate executions.
  - Non-blocking stale policy eviction purges NetQoS rules when devices leave to prevent IP leaks to subsequent DHCP leases.

### 1. 📡 Wi-Fi Channel & Spectrum Analyzer
- **Dual Visual Modes (Spectrum Curves & Live RSSI History)**:
  - **📊 Spectrum Curves**: Real-time parabolic bell curves showing all nearby Wi-Fi networks and channel widths across 2.4 GHz and 5 GHz.
  - **📈 Live RSSI History Tracker**: Live timeline canvas plotting real-time signal strength (dBm) over the last 60 seconds with threshold guidelines (-30 dBm Excellent, -50 dBm Good, -67 dBm Fair/Streaming, -80 dBm Weak, -90 dBm Dropping), jitter statistics, min/max values, and area gradient fills. Perfect for walking around to detect Wi-Fi dead zones and interference.
- **Detailed Network Inventory**:
  - **SSID** (Network Name) & **BSSID** (MAC Address).
  - **Channel & Bandwidth**: 20 MHz, 40 MHz, 80 MHz, 160 MHz.
  - **Signal Strength**: Both percentage (`0 - 100%`) and precise **RSSI** (`-30 dBm` to `-95 dBm`).
  - **PHY / Wi-Fi Standard**: Wi-Fi 6 (`802.11ax`), Wi-Fi 5 (`802.11ac`), Wi-Fi 4 (`802.11n`), etc.
  - **Security & Authentication**: WPA3-Personal, WPA2-Personal, Open, etc.
  - **Active Network Highlighting**: Currently connected network is highlighted with a gold star (★) and live link stats.
  - **Search & Band Filtering**: Instant filter by SSID, MAC, or Band (2.4 GHz / 5 GHz / All).

### 2. 📊 Channel Congestion & Rating Engine
- **Interference Scoring**: Evaluates co-channel and adjacent-channel interference across all 2.4 GHz and 5 GHz channels.
- **Star Ratings & Congestion Scores (0-100)**: Clear star ratings (`★★★★★`) and health indicators.
- **Smart Hotspot / Router Recommendation**:
  - Automatically identifies the cleanest, non-overlapping channels (e.g. Channel 1, 6, or 11 on 2.4 GHz; clean channels on 5 GHz) to give you the fastest speed with zero packet drops.

### 3. ⚡ Internet Speed Test & Live Traffic Monitor (Multi-CDN Engine)
- **Multi-CDN Resilient Engine**:
  - Automatically probes and benchmarks across a pool of tier-1 global CDNs and speed test servers (OVH Telecom, Microsoft Azure CDN, jsDelivr, Hetzner, httpbin).
  - **Pre-flight Endpoint Selection**: Automatically tests latency and selects the fastest responsive endpoints, completely bypassing regional ISP blocks or Cloudflare throttling.
- **Real-World Multi-Stream Throughput**:
  - 4 parallel download workers continuously saturating the line for the full test duration.
  - Real sliding-window instantaneous throughput and animated radial speedometer needle.
  - Multi-stream upload benchmark delivering real binary payload to live echo/benchmark servers.
  - **No Fake Fallback Numbers**: Every displayed metric is derived from actual bytes transferred over the network interface.
- **Real-time Adapter Throughput Monitor**:
  - Continuous live upload and download bandwidth monitor updating every second directly from the active wireless network interface.

### 4. 🔥 Mobile Hotspot Creator & Manager (with High OS Priority, QoS & Admin Manifest)
- **🛡️ Full Administrator Manifest & Privilege Gating**:
  - Application includes a native `app.manifest` declaring `<requestedExecutionLevel level="requireAdministrator" />`. All privileged operations (`arp -s`, `netsh advfirewall`, `New-NetQosPolicy`, ICS virtual adapter configurations) execute with verified administrative rights rather than failing silently.
- **⚡ Deadlock-Free Asynchronous Process Pipeline**:
  - Replaced synchronous standard stream reading with asynchronous, non-blocking execution (`RunPowerShellAsync` reading `StandardOutput` and `StandardError` concurrently with `WaitForExitAsync` and `CancellationTokenSource`). Eliminates parent process hangs and "hotspot stuck in transition" issues caused by full OS pipe buffers.
- **🌐 Tri-Vector Internet Reachability Verification**:
  - `CheckInternetAvailableAsync` employs multi-vector probing: ICMP Echo Ping + Layer 4 TCP Port 443 handshake to `1.1.1.1` + HTTP 204 head probe. Completely immune to networks, hotels, or enterprise firewalls that block or deprioritize ICMP.
- **🧠 Upstream-Aware Intelligent Watchdog & Backoff**:
  - Differentiates upstream ISP outages from local SoftAP failures. Auto-reset is automatically suspended if the host PC's upstream network is offline.
  - Rate-limited consecutive resets: caps auto-resets at 3 consecutive attempts, pausing for a 90-second backoff cooldown to prevent infinite reset loops.
- **📊 100% Honest Telemetry & Accounting**:
  - Zero fabricated data usage: totals come from real byte deltas on the virtual network adapter, split evenly across online devices (Windows exposes no per-client counters).
  - Speed test strictly reports honest measurements with no artificial minimum fallbacks.
- **🔐 Encrypted Settings & Silent Elevated Startup**:
  - Hotspot and proxy passwords are DPAPI-encrypted (current-user scope) inside `settings.json`.
  - Autostart uses a highest-privileges logon scheduled task, so the app starts elevated without a UAC prompt.
  - Disabling the proxy restores the original system proxy instead of leaving a stale override.
- **🔒 Input Validation & Injection Hardening**:
  - Strict escaping of PowerShell string literals (`$`, `"`, `` ` ``) in SSID and password parameters.
  - Strict regex/IP address parsing for all MAC and IP address inputs across firewall, ARP, and QoS commands.
  - Captive portal URLs strictly validated for `http://` and `https://` schemes before system browser dispatch.
- **🌐 Upstream Connection Top Priority (Prioritized Over Host PC Browsers)**:
  - Enforces kernel-level NetQoS priority for hotspot transit traffic (`192.168.137.0/24`) with **Precedence 128**, **802.1p Tag 7** (Network Control / Voice), and **DSCP 46** (Expedited Forwarding).
  - Local desktop web browsers (`chrome.exe`, `msedge.exe`, `firefox.exe`, `brave.exe`, `opera.exe`, `vivaldi.exe`, `tor.exe`) are constrained to **Precedence 64**, **802.1p Tag 1** (Background), and **DSCP 8** (Scavenger).
  - By using Precedence 128 for baseline transit, individual connected client priorities (**Precedence 130 - 240**), QoS bandwidth limits (**Precedence 245**), and device blocks (**Precedence 255**) take full hierarchical precedence over the general transit queue while desktop browsers remain strictly deprioritized.
- **✅ Enforced, Verified & Self-Cleaning NetQoS**:
  - **Scoped QoS Packet Scheduler binding**: rate limiting and 802.1p tagging require the `ms_pacer` binding. It is enabled on the hotspot virtual adapter and, when explicitly allowed, on the single upstream adapter only — never blanket-enabled across VPN/Hyper-V/Bluetooth adapters. A disabled upstream adapter is reported with the exact remediation command instead of being silently reset.
  - **Driver-Aware NIC Priority & VLAN Activation (upstream only)**: discovers supported `ValidDisplayValues` on the upstream physical adapter and commits once per session only upon verified success, so NIC drivers preserve 802.1p priority tags. Original route metrics and NIC priority/VLAN values are persisted before any change and restored on stop, exit, or the next startup — even after a crash.
  - **Consolidated Gigabit Ethernet Link Speed Preservation (Anti-10Mbps Downshift)**: powered by a unified `EthernetSpeedOptimizer` engine shared seamlessly across Active Reconnect and Hotspot Priority. Features a genuine opt-in toggle (defaults to disabled/off with one-time profile migration from v1.3.1, immediate toggle-off persistence, and atomic write synchronization); safe reversible driver defaults ("Restore Defaults" button enabled only when opt-in is off, backed by a persistent `HasModifiedDriverProperties` tracking marker that protects untouched adapters and manual Device Manager preferences, and strictly avoids re-arming `10 Mbps First` on WOL without prior explicit backup evidence); symmetric property coverage including `Auto Disable Gigabit`, `Green Ethernet`, `Energy-Efficient Ethernet`, `Advanced EEE`, `Power Saving Mode`, and `Gigabit Lite`; distinct `ETH_SKIPPED` handling with 5-minute TTL caching preventing unverified dock/USB adapters from thrashing recoveries; verified-only full audit caching (30-minute TTL activated only when verified adapters exist without failures); driver read-back verification with 3 asynchronous retries (with no trailing sleep) across both audit and restore routines; unified shared 802.3 adapter filter helper eliminating filter drift; SemaphoreSlim concurrency serialization gating both Hotspot Priority and Active Reconnect paths; per-adapter transition-based 10 Mbps cache invalidation eliminating multi-adapter crosstalk; and self-contained sleep/resume invalidation (`PowerModes.Resume`). Systematically disarms driver power-saving throttles and restores `Speed & Duplex` to Auto-Negotiation only when explicitly opted in by the user.
  - **Verified policy creation & default-level verification**: every per-client QoS limit and priority is read back with `Get-NetQosPolicy`; default priority removals are verified before cache commit. The UI reports the verified throttle rate, 802.1p, DSCP, and precedence, or the real error message.
  - **Automatic Policy Activation upon DHCP Lease Acquisition**: when a connecting device receives its IP from DHCP, its saved QoS bandwidth limit and priority levels are automatically applied without requiring manual rule refreshes.
  - **Automatic Policy Restoration on Unblock**: unblocking a previously blocked device immediately restores its configured priority and QoS limits once an IP is known, without waiting for reconnect or manual refresh.
  - **Per-MAC Concurrency Serialization (`SemaphoreSlim`)**: eliminates race conditions and "policy already exists" conflicts between background DHCP auto-enforcement and manual user adjustments, with automatic semaphore pruning.
  - **In-Memory Policy State Cache with Full Invalidation Integrity**: verified policies are cached by MAC + IP. Invalidation traps are eliminated: cache entries are proactively cleared on block, unblock, disconnect, and IP reassignment (with empty/hyphen IP filtering) so the UI never reports active status for deleted kernel policies.
  - **Default Priority 5 Lightweight Bypass**: clients at standard Priority 5 rely on baseline Hotspot Transit QoS (Precedence 128) without creating redundant individual NetQoS policies, cutting connect-time PowerShell spawns on HDD by 50%.
  - **Stale policy eviction**: if DHCP hands an address previously used by another device to a new one, the old per-IP QoS/priority policy is removed automatically.
  - **Full cleanup**: stopping the hotspot and exiting the app remove every `Hotspot_*` NetQoS policy, so stale per-IP rules never survive a session.
- **⚡ HDD & Low-Spec Storage Performance Overhaul**:
  - **No Cold-Start Thrashing**: Hotspot transit rules and process prioritization are engaged on hotspot activation rather than loading heavy PowerShell modules on application cold boot. Saved blocked clients are enforced in a non-blocking background task during startup.
  - **Adaptive Wi-Fi Scanner Cadence**: Wi-Fi network scanning runs every 5 seconds on the "Analyzer" tab, and scales back to 25 seconds when using Hotspot or Stabilizer tabs to prevent constant `netsh.exe` disk seeking.
  - **ExitCode-Verified Scheduled Task Deduplication**: `schtasks.exe` is only invoked when startup preferences or executable path genuinely change and cache is only committed when execution succeeds with `ExitCode == 0`.
  - **Optimized 2-Second Client Polling**: Cuts background ARP and tethering telemetry queries in half while maintaining real-time responsiveness.
- **🛡️ "Refresh Rules" Quick Enforcement Button**:
  - Located directly beside **Refresh Clients** in the Connected Client Devices card.
  - Re-applies and re-asserts all active QoS rate limits, client priority tags (1-7), static ARP blackholes, firewall blocks, and upstream transit prioritization in a single click.
- **⚡ High Process Priority & Safe Power Hygiene**:
  - Process elevates safely to `High` priority (avoiding `RealTime` to prevent starving OS input/audio/DWM).
  - `SetThreadExecutionState(ES_CONTINUOUS | ES_SYSTEM_REQUIRED | ES_AWAYMODE_REQUIRED)` executed directly on the persistent UI thread and cleanly released on application exit.
  - ICS registry values and service startup mode are snapshotted before modification and restored on stop, exit, or next startup. No child process is ever elevated to `RealTime` priority.
  - Full Windows shutdown/reboot compatibility: window close interceptor respects `SessionEnding` to allow clean OS shutdown.
- **🛑 Rock-Solid Device Disconnect & Permanent Block**:
  - **Immediate Connection Cut & L2/L3 Drop**: Clicking **Block** immediately severs client transit, installs persistent static ARP poison, enforces kernel NetQoS freeze, and seals Windows Defender Firewall drop rules without conflicting unblock timers.
  - **Multi-Layer Kernel Isolation**:
    - **Layer 2 Static ARP Blackhole (`00-00-00-00-00-00`)**: Forces the host NIC to forward frames destined for the blocked IP into a null sink, killing communication immediately at the link layer.
    - **Kernel NetQoS 8 bps Clamp (`Precedence 255`)**: Hard-freezes bandwidth at 1 byte/sec on both Source and Destination IP addresses.
    - **Windows Defender Firewall (Inbound & Outbound)**: Drops all transit and local packets, including UDP/TCP 53 (DNS) and UDP 67 (DHCP) to block DNS lookup and DHCP lease renewals.
    - **Robust MAC Address Normalization**: Client MAC lookup handles all variations (hyphenated `f4-34-...`, colon-delimited `F4:34:...`, and clean hexadecimal `F434...`), ensuring IP resolution never misses (`client.IpAddress != '-'`) and rules are reliably applied.
    - **Continuous Watchdog Auto-Seal**: If a blocked device attempts to reconnect or is assigned a different IP, the watchdog detects the MAC and immediately seals the new IP.
    - **Persistent Blacklist**: Saved to `%APPDATA%\WifiAnalyzerHotspot\settings.json` across app and PC restarts.
- **📻 Dynamic Single-Channel Concurrency (SCC) Hardware Detection**:
  - The Hardware Radio Architecture panel dynamically detects your real network connection:
    - **When connected to Wi-Fi**: Shows your actual network name (SSID) and operating channel, explaining how Windows SCC synchronizes SoftAP to prevent disconnections.
    - **When on Ethernet / Cable / Disconnected**: Explains that SCC is inactive and all 2.4 GHz and 5 GHz channels are unlocked for independent broadcasting.
- **📜 Automatic Reset & Recovery Event Log**:
  - Dedicated card in the Hotspot view that records every auto-recovery event with exact timestamps and trigger reasons (`Watchdog: No Client Data Flow`, `Watchdog: Hotspot Stuck in Transition`, `Manual User Trigger`, etc.).
  - Includes a "Clear Log" button and live event counter badge.
- **🚫 Zero Phantom / Ghost Devices Fix**:
  - Eliminated stale Windows ARP cache resurrection loops that previously caused disconnected devices to linger as `Device (IP)`. Only true WinRT-authenticated associated clients are displayed.
- **⚡ Real-Time In-Process Client Polling Engine (<10ms)**:
  - Compiled direct in-process Windows Runtime C# APIs (`Windows.Networking.NetworkOperators.NetworkOperatorTetheringManager`).
  - Cuts background telemetry query time from 2500ms down to **under 10ms** with zero CPU consumption.
  - Client devices table refreshes smoothly every **1 second** with zero UI stutter, button freezing, or reentrancy lockouts.
- **⚡ Hardware SendARP-First Reachability Verification**:
  - Probes live Layer 2 radio connectivity via raw `SendARP` packets answered directly by client device Wi-Fi chips in 1-3ms (immune to phone lock-screen sleep, firewall drops, or ICMP blocks).
  - Accompanied by fast ICMP Echo and TCP fallback (port 80/443).
- **⏱️ Configurable Watchdog Check Frequency Dropdown**:
  - Selectable consecutive check thresholds: **`2s (Ultra-Fast)`**, **`3s (Aggressive)`**, **`5s (Recommended)`**, **`10s (Standard)`**, **`15s (Relaxed)`**, and **`30s (High Tolerance)`**.
- **📶 Per-Client Priority System (1 - 7, Lower = Higher Priority)**:
  - Configure traffic priority directly from the connected devices table:
    - **Priority 1 (Highest)**: Real-time network control, mapped to 802.1p tag `7` and DSCP `46` (Expedited Forwarding). Zero-latency scheduling queue for critical devices.
    - **Priority 2 (High)**: Voice and low-latency interactive audio, mapped to 802.1p `6` and DSCP `34`.
    - **Priority 3 (Elevated)**: Streaming video and gaming, mapped to 802.1p `5` and DSCP `26`.
    - **Priority 4 (Normal)**: Accelerated data, mapped to 802.1p `4` and DSCP `18`.
    - **Priority 5 (Default)**: Standard Best Effort traffic, mapped to 802.1p `3` and DSCP `0`. Default priority for all new connected devices.
    - **Priority 6 (Low)**: Deprioritized background traffic, mapped to 802.1p `2` and DSCP `10`.
    - **Priority 7 (Lowest)**: Scavenger class, mapped to 802.1p `1` and DSCP `8`. Gets the lowest packet scheduling priority.
  - **Hardware MAC Address Persistence Across Restarts**: The priority selected for each device is permanently saved by physical MAC address in `%APPDATA%\WifiAnalyzerHotspot\settings.json`. When that device reconnects or after the app or PC restarts, its custom priority is automatically retrieved and re-enforced in the Windows kernel.
- **🚦 Granular Per-Client Bandwidth Throttling / QoS (with Hardware Persistence)**:
  - Cap individual client speeds with one-click QoS limits via native Windows `New-NetQosPolicy`:
    - **Ultra-Light Low Bandwidth Caps**: **`30 KB/s`** (240 kbps), **`100 KB/s`** (800 kbps), **`300 KB/s`** (2.4 Mbps) tailored specifically for metered, capped, or low-speed networks.
    - **High-Speed Caps**: **`1 Mbps`**, **`2 Mbps`**, **`5 Mbps`**, **`10 Mbps`**, **`20 Mbps`**, or **`Unlimited`**.
  - Rate limits are automatically remembered by MAC address in `%APPDATA%\WifiAnalyzerHotspot\settings.json` and restored across restarts.
- **📊 Cumulative Session Data Usage per Device**:
  - Estimates each device's share of cumulative download and upload data (`↓ MB • ↑ MB`) from real adapter deltas throughout the hotspot session.
- **Multi-Vector Client Data Flow Health Check**:
  - Multi-vector verification (ICMP Echo + Layer 4 TCP Port 80/443 + Hardware ARP Link Verification) eliminating false "No Data" flags.

### 5. 🛡️ Connection Stabilizer & Reconnect Guardian
- **⚡ Top Active Network Link Speed Display (Wi-Fi or Ethernet)**:
  - Dynamically detects the primary connected network adapter (Gigabit / Fast Ethernet or Wi-Fi 6 / 5) and displays its negotiated hardware link speed at the top of Active Reconnect (e.g. **`1.0 Gbps (Ethernet)`**, **`100 Mbps (Ethernet)`**, or **`866 Mbps (Wi-Fi: Africa)`**).
- **🔄 On-Demand Manual Reconnect / Reset Button**:
  - `[⚡ RECONNECT / RESET NOW]` button placed directly beside Start/Stop Active Reconnect.
  - Instantly executes the configured recovery mode (Adapter Reset, DHCP Renew, Radio Cycle, or Fast Re-auth), refreshes ARP cache, renegotiates IP lease, and logs the manual recovery event.
- **Continuous Hotspot Watchdog with 15s Auto-Reset Countdown**:
  - Continuously monitors client data flow and underlying hotspot infrastructure (ICS `SharedAccess` service, Wi-Fi Direct virtual adapter IP `192.168.137.1`, and upstream internet connectivity).
  - Reduced stuck countdown from 30s down to **15s**, providing an audible/visual grace alert with one-click `[Cancel Auto-Reset]` and `[Reset Now]` options.
- **Complete Settings Persistence Across App & PC Restarts**:
  - Automatically preserves and restores all configurations in `%APPDATA%\WifiAnalyzerHotspot\settings.json`:
    - **Active Keep-Alive Settings**: Target host (`1.1.1.1`), ping interval, probe method (ICMP/TCP/HTTP), active state.
    - **Active Reconnect Settings**: Target SSID (`Africa` / `Ethernet`), drop threshold (2/3/5 drops), recovery mode, grace buffer delay, active state.
    - **Hotspot Configuration & Watchdog**: SSID, password, band/channel, watchdog interval, auto-reset watchdog toggle.
- **Configurable Log Buffers (50, 100, 300 entries)**:
  - Dropdown selectors on both **Active Keep-Alive (Heartbeat Log)** and **Active Reconnect (Watchdog Event Log)** to select log retention limits (`50`, `100`, `300`).
- **Ethernet & Wi-Fi Active Reconnect**:
  - Automatic link loss detection with user-configurable drop threshold.
  - Multi-tier recovery strategies supporting both **Ethernet Cable Connections** and **Wi-Fi** (Adapter Reset, DHCP Renew, DNS Flush, ARP Cache Reset).
- **Active Keep-Alive Pulse**:
  - Continuous ping pulse (ICMP/TCP/HTTP) to prevent network adapter power throttling or ISP idle disconnects.

### 6. 🚀 Windows Startup & Automation Settings
- **Launch on Windows Startup**: Configure registry `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` seamlessly without requiring admin elevation.
- **Start Minimized to System Tray**: Option to boot cleanly into the Windows notification tray without popping up on the screen.
- **Auto-Start Hotspot on Launch**: Automatically activates the Mobile Hotspot as soon as the app starts.
- **Auto-Start Stabilizer Keep-Alive**: Automatically begins active connection stabilization on startup.

### 7. ⚙️ Settings, Secure DNS, Captive Portal & Proxy
- **Top Header Quick Settings (⚙️ Gear Icon)**: Accessible directly from the main window toolbar.
- **🔒 Secure DNS (DNS-over-HTTPS / DoH)**: Toggle Secure DNS resolution On/Off with Cloudflare, Google, Quad9, AdGuard, or custom providers.
- **🌐 Active Keep-Alive HTTP HEAD Captive Portal Mode**: Sends lightweight HTTP HEAD requests to standard captive portal detection endpoints to keep public/hotel Wi-Fi connections alive without timing out.
- **🛡️ Proxy & Advanced Network Conditions**: System Proxy or Custom Manual Proxy support with probe timeout and VPN buffer delay settings.

### 8. 🎨 Vibrant Color-Coded Vector Icons & Collapsible Sidebar
- **Vibrant, High-Contrast Color Badging**:
  - Replaced monochrome font glyphs with high-definition, hand-crafted WPF vector geometry (`Path`) housed in custom 30×30 tinted badge containers:
    - 📡 **Spectrum & Channels**: Electric Cyan (`#00E5FF`) broadcast tower with radiating spectrum waves.
    - 📊 **Channel Ratings**: Vibrant Golden Amber (`#FFD600` / `#FFC400`) 3-bar signal analytics with optimal-channel sparkle.
    - ⚡ **Speed Test & Live Traffic**: High-voltage Electric Neon Green (`#00E676`) lightning bolt with inner speed streak.
    - 🔥 **Mobile Hotspot**: Fiery Orange & Yellow (`#FF3D00` / `#FF9100` / `#FFEE58`) dual-layer flame.
    - ℹ️ **Network Info**: Crisp Sky Blue (`#00B0FF` / `#40C4FF`) circular information badge.
    - 🛡️ **Connection Stabilizer**: Glowing Emerald (`#00E676`) protection shield with mint checkmark.
- **Flawless Recognition in Collapsed Mode**:
  - Each icon's vibrant color theme makes navigation instant, intuitive, and identifiable from across the room even when text labels are hidden.
- **Vector Active Wi-Fi Signal Badge**:
  - Minimized adapter status card features a vector 3-wave Wi-Fi signal beacon dynamically colorized based on actual signal strength (`#00E676` Green, `#00E5FF` Cyan, `#FFEA00` Yellow, `#FF5252` Red).
- **Instant Collapse / Expand Toggle**: Click the sidebar `[ ◀ / ▶ ]` chevron button or the top content header hamburger `[ ☰ ]` button.
- **Compact Icon-Only Mode (68px)**: Collapses the full 230px sidebar down to 68px, reclaiming 162px of horizontal screen estate for data tables, spectrum graphs, and connected clients.
- **Small Screen & High-DPI Optimization**: Lowered window minimum dimensions (`MinWidth="760"`, `MinHeight="540"`) with horizontal scroll support on device tables to guarantee flawless rendering on 1366x768, 720p, or 125%/150% scaled displays.
- **Settings Persistence**: Sidebar state (`IsSidebarCollapsed`) is automatically remembered and restored from `%APPDATA%\WifiAnalyzerHotspot\settings.json`.

---

## 🛠️ Project Structure

```text
├── WifiAnalyzerHotspot.exe          # Compiled single-file application executable
├── WifiAnalyzerHotspot/
│   ├── WifiAnalyzerHotspot.csproj   # .NET 9 WPF Project Configuration
│   ├── App.xaml / App.xaml.cs       # Application resources & converters
│   ├── MainWindow.xaml / .cs        # Main dark-themed user interface
│   ├── Controls/
│   │   ├── SpectrumCanvas.cs        # High-performance vector spectrum canvas
│   │   ├── RssiTimelineCanvas.cs    # Real-time RSSI signal strength timeline canvas
│   │   └── SpeedGauge.xaml / .cs    # Animated speed dial gauge
│   ├── Converters/
│   │   └── Converters.cs            # WPF value converters
│   ├── Models/
│   │   ├── WifiNetwork.cs           # Wi-Fi network model
│   │   ├── ChannelRating.cs         # Channel congestion model
│   │   ├── SpeedTestMetrics.cs      # Speed test & traffic models
│   │   ├── HotspotConfig.cs         # Hotspot state & client models (QoS, cumulative MB/GB)
│   │   ├── RssiHistoryPoint.cs      # Live RSSI time-series data points
│   │   └── AppSettingsModel.cs      # Settings model (Startup, Secure DNS, Captive Portal, Proxy)
│   ├── Services/
│   │   ├── WifiScannerService.cs    # Native WLAN & netsh scan engine
│   │   ├── ChannelAnalysisService.cs# Channel interference rating algorithm
│   │   ├── SpeedTestService.cs      # Ping, Jitter, Download, Upload engine
│   │   ├── NetworkMonitorService.cs # Live bandwidth monitor
│   │   ├── HotspotService.cs        # Windows Mobile Hotspot manager & NetQoS engine
│   │   ├── ConnectionStabilizerService.cs # Active keep-alive & reconnect service
│   │   └── NetworkSettingsService.cs# Settings persistence & Windows startup manager
│   └── ViewModels/
│       ├── MainViewModel.cs         # Core MVVM coordinator
│       └── RelayCommand.cs          # ICommand implementation
```

---

## 💻 Technical Requirements

- Windows 10 (Version 1903+) or Windows 11
- .NET 9.0 Desktop Runtime (installed on system)
