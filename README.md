# 🌳 Oak Browser

[![Download for Windows](https://img.shields.io/badge/Download_for_Windows-16834B?style=for-the-badge)](https://github.com/oakbrowserofficial/OakBrowser-Releases/releases/latest/download/OakBrowser-win-Setup.exe) [![Portable ZIP](https://img.shields.io/badge/Portable_ZIP-305363?style=for-the-badge)](https://github.com/oakbrowserofficial/OakBrowser-Releases/releases/download/v0.7.0/OakBrowser-0.7.0-Windows.zip)

**Windows x64 · 0.7 Early Access** · [Release notes and all downloads](https://github.com/oakbrowserofficial/OakBrowser-Releases/releases/latest)

- **Download for Windows** — Run `OakBrowser-win-Setup.exe` for a Start menu shortcut and in-app updates.
- **Portable ZIP** — Right-click the ZIP, choose **Extract All**, then open **OakBrowser.exe** in the extracted folder. Keep the other files alongside it.

Both builds are unsigned and require [Microsoft Edge WebView2](https://developer.microsoft.com/en-us/microsoft-edge/webview2/).

---

Oak Browser is a tabbed desktop browser built on **.NET 9 + Microsoft Edge WebView2**.
It uses **DuckDuckGo** as its search engine everywhere and screens **every single
network request** through a local security engine — nothing is sent to any cloud.

> **Built with OpenCode.**

```
OakBB/
├── OakBB.csproj              # .NET 9 WinForms + WebView2 project
├── Program.cs
├── assets/
│   ├── app.ico               # app + window icon
│   ├── index.html            # Oak Browser Start page (oakbb.home) — DuckDuckGo search + live shield stats
│   ├── settings.html         # ⚙ Settings page (oakbb.home/settings.html)
│   ├── bugreport.html        # 🐞 Report-a-bug page → %APPDATA%\Oak Browser\bugreports
│   └── blocklists/           # built-in protection lists (compiled into the app)
│       ├── ads.txt           #   ad networks (46,000+ domains, merged & de-duplicated)
│       ├── trackers.txt      #   analytics / cross-site tracking
│       └── threats.txt       #   malware, phishing, cryptojacking (149,000+ hosts)
└── src/
    ├── MainForm.cs           # window, tab strip, toolbar, omnibox, request + cookie interception
    ├── BrowserTab.cs         # one tab = WebView2 + header
    ├── TabHeader.cs          # clickable tab button (title + ✕)
    ├── Chrome.cs             # Win32/DWM helpers for the custom (Firefox-style) window chrome
    ├── Ui.cs                 # DPI-aware sizing (no clipping on 125%/150% displays)
    ├── SecurityEngine.cs     # blocklists, matching, counters, block-page
    ├── SecurityDialog.cs     # 🛡 Security Center UI
    ├── AdShield.cs           # injected script that hides/removes in-page ad slots
    ├── DownloadScanner.cs    # ⬇ downloads: VirusTotal (hash) + Microsoft Defender (file)
    ├── VirusTotalScanner.cs  # 🧪 SHA-256 lookups + optional uploads against virustotal.com
    ├── DownloadDialog.cs     # ⬇ "Download this file?" confirmation
    ├── HomeBridge.cs         # JS ↔ app bridge for the start page (wallpapers, widget tiles, bug reports…)
    ├── DomainCorrector.cs    # omnibox typo auto-correct ("gogle.com" → google.com)
    ├── History.cs            # local browsing history (history.jsonl)
    ├── UpdateChecker.cs      # ⬆ automatic updates: GitHub Releases and custom JSON feeds
    ├── ScreenshotTool.cs     # 📷 built-in screenshots (PNG + clipboard, nothing uploaded)
    ├── Settings.cs           # persisted settings (%APPDATA%\Oak Browser\settings.json)
    └── Theme.cs              # accent colors + Firefox Proton-style light/dark chrome themes
```

## Build & run

```powershell
dotnet build OakBB\OakBB.csproj -c Release
OakBB\bin\Release\net9.0-windows\OakBrowser.exe
```

Requires the [WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/)
(preinstalled on Windows 10/11) and the .NET 9 SDK to build.

## Features

| Feature | How it works |
|---|---|
| 🦆 **DuckDuckGo by default, your engine when you want it** | The omnibox sends anything that isn't a URL to your chosen search engine, and the start page search box does the same. **DuckDuckGo is the default** (and the safer option); Google, Brave and Bing (Microsoft Edge) can be picked in Settings → *General* → *Search engine* — switching away from DuckDuckGo always asks for confirmation first. The engine deliberately isn't switchable from the toolbar: Settings is the only place it changes. |
| 🙅 **No "get our browser" nags** | DuckDuckGo's install promos are removed on-page: the "Get Our Windows Browser" card ("Protect your data as you search, browse, and use AI."), "Upgrade to our Private Browser" blurbs, "Install DuckDuckGo" badges and the "Protection. Privacy. Peace of mind." tagline strip — you're already using it. The ☰ menu and search box are never touched. |
| ✨ **Typo auto-correct** | Misspelled addresses fix themselves: `gogle.com`, `google.con` or `amazin` navigate straight to the right site instead of a dead page. Fuzzy matching against ~190 popular sites, with TLD fixes (`.con` → `.com`) and scheme typo repair (`htps://`). Correctly spelled words still search normally. |
| 🛡 **Ad blocker** | Every WebView2 request is matched against a built-in list of **46,000+ ad domains** (merged from AnudeepND + AdAway, de-duplicated — compiled into the app), **plus third-party path heuristics** that catch ad endpoints served from shared CDNs. Blocked → request never fires. |
| 🧹 **In-page ad shield** | DNS-level blocking can't catch ads a site renders from its own domain (Fandom and other wiki farms), so an injected script additionally hides and removes rendered ad slots — Google AdSense/DFP containers, Taboola/Outbrain widgets, sticky/interstitial ads and anti-adblock banners — and keeps sweeping as ads are lazily injected while you scroll. **Social media ads are blocked on-site too**: on YouTube the player API responses are scrubbed of ad schedules before the player reads them (video ads never start), feed/home/search ad slots are hidden, Skip is auto-clicked, overlay banners dismissed and any ad that does slip through is ended early; on Facebook & Instagram "Sponsored" posts are removed from the feed; on TikTok sponsored feed items; plus promoted posts on X and Reddit. It follows the Ads/Trackers toggles in the Security Center and fails open (shield stays up) if the bridge is unavailable. |
| 👁 **Tracker blocker** | Analytics, fingerprinting and attribution domains (GA4, Meta Pixel, Criteo, Hotjar, LogRocket…), the same third-party path heuristics, and **tracking parameters (`utm_*`, `fbclid`, `gclid`…) stripped from every address-bar navigation and link you open**. |
| 🕵️ **Privacy hardening** | `Referer` is trimmed to just the origin on third-party requests (no full-URL leaks) and every request sends **Do-Not-Track + Global-Privacy-Control** signals. |
| 🍪 **Third-party cookie guard** | Requests to a site other than the one you're on never carry cookies, and third-party `Set-Cookie`s are deleted from the profile immediately — third parties can't follow you or recognize you later. First-party logins (including SSO/redirect hops) are untouched. |
| 🦠 **Virus & threat protection** | **149,000+ known malware/phishing/cryptojacking hosts** (Phishing Army, CERT.pl, OpenPhish, cryptojacking feeds — merged, de-duplicated, compiled in) get a red block page; every completed download is scanned with **Microsoft Defender** (`MpCmdRun.exe`) and auto-quarantined if infected. |
| 🧭 **Phishing guard** | Top-level navigation to bare IP addresses (classic phishing pattern) is blocked; plain `http://` sites are silently upgraded to HTTPS (once per host, loop-safe). |
| 📊 **Security Center** | Click the **🛡 N** button: live per-category counters, full log of recent blocked requests, and toggles for every protection. The shield itself cools to warm as you switch protections off — green → lighter green → yellow → orange → burnt orange → red — with the color alone carrying the state. |
| 🗂 **Tabbed browsing** | Full tab bar — `Ctrl+T` new tab, `Ctrl+W` close, `Ctrl+L` omnibox, middle-click a tab to close, pop-ups/middle-click links open as tabs. |
| 😴 **Sleeping tabs** | Background tabs fall asleep after a configurable number of minutes (default 15): their WebView2 is suspended and most of its memory is freed. Sleeping tabs are dimmed in the tab strip and wake instantly when clicked. Tabs playing media or mid-navigation simply refuse to sleep and try again on the next sweep. |
| 🪶 **Lightweight mode** | For older PCs: forces tab sleeping with a short 2-minute timer and turns off the custom background image. |
| 🧩 **Start page widgets** | Shortcut tiles under the search box, editable right on the Start page: **✎ Edit tiles** opens edit mode — click a tile to rename/re-address it, ✕ removes it, ＋ adds a new one. Also customizable in Settings → *Start page widgets* (one `Name \| URL` per line); when nothing is configured the defaults **YouTube, Reddit and Wikipedia** are shown. Tiles show the site's logo (DuckDuckGo's icon CDN, the site's own favicon as fallback, a colored letter avatar if both fail). |
| ⬇ **Download confirmation** | Before anything is saved, Oak Browser asks *"Download this file?"* — showing the file name, the site it comes from and where it will land. Cancel stops it before a single byte is written. |
| 🧪 **VirusTotal download scanning** | Optional, opt-in by key: paste your own free API key in Settings → Privacy & security and every download's SHA-256 fingerprint is checked against **~70 antivirus engines** before you can open it. 2+ detections → the file is deleted instantly and the site it came from is **permanently blocked** (added to your blocklists, survives restarts). 1 detection → kept but flagged. No key, or a file VT has never seen → the local Microsoft Defender scan takes over (unknowns can optionally be uploaded for a fresh scan, off by default). Only the fingerprint leaves your machine — never the file, unless you enable uploads. |
| ⚙️ **Settings tab** | The ⚙ button next to ⌂ opens a card-style settings page — *General* (search engine, your own homepage, restore session), *Privacy*, *Threat protection*, *Filter lists*, *Download scanning* and *Appearance* — with toggle switches, your accent color (Oak Green, Yellow, Red, Purple, Black, White), a light or dark color mode under General — all saved to `%APPDATA%\Oak Browser\settings.json`. |
| 🖼 **Custom background image** | Pick any picture from your PC under *Appearance → Background image* — it sits behind the Start page and Settings under an automatic readability scrim, in both dark and light mode. The file is copied to `%APPDATA%\Oak Browser\wallpaper` (so the original can move) and never leaves your machine; scripts on web pages can't read it back. |
| 🏠 **Homepage & restore session** | Set any homepage (default `oakbb.home`); new tabs and the ⌂ Home button open it. *Restore session* reopens your tabs after a restart. |
| 🕘 **Local history** | Visited pages are kept in a local `history.jsonl` file (never uploaded). Turn recording off with *Browsing history*, or wipe it automatically with *Clear history on exit*. |
| 🐞 **Report a bug** | The form counts 10–100 words using the Windows English dictionary and corrects likely typos before saving. A Windows profile can save one report every 12 hours. Reports stay in `%APPDATA%\Oak Browser\bugreports` and can be opened in Explorer from the confirmation page. |
| 🪟 **Split-screen browsing** | The **⧉ toolbar button** (or `Ctrl+Alt+S`, or the ☰ menu) splits the current tab into two panes with a draggable divider — two sites side by side in one tab. The omnibox and back/forward/reload act on the pane you used last; both panes get the full protection pipeline (blocklists, cookie guard, HTTPS upgrade, history). Click ⧉ again to collapse the split. |
| 📷 **Built-in screenshot tool** | The **camera button** (or `Ctrl+Shift+S`, or the ☰ menu) captures the pane you're on, saves it to `Pictures\Oak Browser Screenshots` and copies it to the clipboard — one keystroke, nothing uploaded anywhere. |
| ⬇ **Downloads and updates** | The Downloads button opens the download history. It turns green when the configured update feed offers a newer Oak Browser version and gives you options to view downloads or get the update. Installed copies let you choose **Update and restart** for official releases. Custom feeds open manual downloads. **Check for updates** is also available in the ☰ menu. |
| 🍂 **Falling oak leaves** | Small leaves drift down the first page for five seconds after it loads. The animation plays once per launch and respects Lightweight Mode and reduced-motion preferences. |

## Extending the blocklists

Oak Browser embeds the [Public Suffix List](https://publicsuffix.org/list/) to identify
site boundaries, including separately owned sites on shared hosting domains.
The list is distributed under the [Mozilla Public License 2.0](https://mozilla.org/MPL/2.0/).

Drop any `.txt` file into `%APPDATA%\Oak Browser\blocklists\` — one domain per line,
`#` starts a comment, full URLs are fine. The **filename picks the category**:

- contains `track` → trackers (e.g. `trackers-somefeed.txt`)
- contains `threat`, `malware` or `phish` → threats (e.g. `threats-urlhaus.txt`)
- anything else → ads

Recommended free feeds:

```powershell
# Malware domains (abuse.ch URLhaus) — save into %APPDATA%\Oak Browser\blocklists\threats-urlhaus.txt
Invoke-WebRequest -Uri "https://urlhaus.abuse.ch/downloads/text/" -OutFile "$env:APPDATA\Oak Browser\blocklists\threats-urlhaus.txt"
# Phishing domains (Phishing Army)
Invoke-WebRequest -Uri "https://phishing.army/download/phishing_army_blocklist_extended.txt" -OutFile "$env:APPDATA\Oak Browser\blocklists\threats-phishingarmy.txt"
```

Then click **Reload blocklists** in the Security Center (or restart Oak Browser).

## Privacy notes

- Search goes to your chosen engine — DuckDuckGo by default; switching away from it asks for
  confirmation. Oak Browser never proxies, logs or profiles your traffic.
- All blocking runs locally from lists on disk; no telemetry, no crash reporting.
- Downloads: with a VirusTotal key set, only the file's SHA-256 fingerprint is sent to
  virustotal.com; the file itself only ever leaves the machine if you enable uploads.
- The Security Center's log lives only in memory and resets when you close Oak Browser.

## Roadmap ideas

Bookmarks (the ☆ toolbar button already holds the place) · per-site shield exceptions ·
extension support · automatic blocklist updates.

## Publishing Windows updates

Update the project version, informational label and About text. Run Package-Windows.ps1 on Windows x64. In oakbrowserofficial/OakBrowser-Releases, draft a release tagged vX.Y.Z with these four files from bin/releases/X.Y.Z before publishing as Latest.

- OakBrowser-win-Setup.exe for first-time installation and migration
- releases.win.json and OakBrowser-X.Y.Z-full.nupkg for Velopack
- OakBrowser-X.Y.Z-Windows.zip containing the portable app and its dependencies

Update updates.json on the release repository's main branch with version X.Y.Z, the direct installer URL and release notes. Installed copies check the latest GitHub release's Velopack feed when either official feed is selected. Older portable copies need to run Setup once. Users should save work and close portable Oak before running Setup, then use the Start menu shortcut.
