# Snatchr

Snatchr is a Windows x64 tray downloader for video and audio links. The app also opens comment exports created by its Chrome extension. Google Chrome is required for Facebook and Instagram profile scans and for the comments sidebar.

## Install

Get the installer or portable ZIP from [GitHub Releases](https://github.com/Link-erist/snatchr/releases).

- Run **Snatchr-Setup-win-x64.exe** to install for your Windows user without administrator access. Launch Snatchr from the Start menu. To remove it, use **Settings > Apps > Installed apps**. Use Snatchr's **Settings** to clear any saved browser sign-ins before uninstalling if desired.
- For the portable version, extract **Snatchr-win-x64.zip** into a writable folder and open **Snatchr.exe** inside the extracted **Snatchr** folder.

## Download media

1. Paste a URL into the field beside the logo. Snatchr starts checking automatically and shows the available MP4 quality buttons and MP3 when available. If detection fails, the message explains the error and offers **Retry**.
2. Pick a resolution or MP3 and check its estimated size in the preview, when available. Then choose a destination. Snatchr remembers your last folder across launches.
3. Select **Download** to start immediately or go next after the active file. Select **Add to Queue** to hold an item for a later **Download All**. Each item keeps the folder selected when you added it.
4. **Download All** schedules the waiting items present when you click it. Any items you add to Queue afterward wait for another click. Select one or more Queue rows to reveal the download and remove icons. The download icon runs those items next and the remove icon or Delete key removes them before they start. Downloads run one at a time and move to **Downloads** when they start. Select the active item to cancel it or a completed item to open its saved folder.
5. Close the window to hide it in the tray. Both lists stay visible when you reopen Snatchr and clear on **Exit**. Drag by the title bar or use Minimize.

MP4 starts at 720p when the source offers it. The quality buttons show the source resolutions at or above 720p, or a labeled best available option for sources below 720p. For vertical video, Snatchr uses the shorter side as the quality label. MP3 is available when the source reports audio.

The queue runs one download at a time and lives in memory. Hover over a failed row for its error. Site availability depends on yt-dlp extraction and the specific URL. Use individual media links from YouTube, Facebook, Instagram, X, Reddit, TikTok, and other supported sites.

## Browse Uploads

Switch to **Browse Uploads**, paste a YouTube channel, TikTok profile, or Instagram profile URL, and select **Scan uploads**. Snatchr updates the list in batches. You can stop the scan and keep the results already found. If the scanner fails, **Details** shows the error. Dates and durations appear when the site provides them during the scan.

Use **Previous** and **Next** to browse 100 uploads at a time. Selections carry across pages. **Select all** checks the uploads found so far. Pick a format and use **Add to Queue** or **Download Selected**. The 720p and 1080p options are preferences. The downloader chooses the closest available quality if needed. Switch back to **Single Link** to see the queue, view download progress, or change the destination.

**Instagram Reels** and **Facebook Reels** scan in the background with Chrome. A dedicated Chrome window opens when a sign-in or verification is needed. Finish signing in there and Snatchr resumes the scan in the background. Reels without a usable title are numbered in scan order. The count reflects the entries Facebook or Instagram loads in the browser.

Fresh portable installs store their separate Chrome profiles in `%LOCALAPPDATA%\Snatchr\InstagramProfile` and `%LOCALAPPDATA%\Snatchr\FacebookProfile`. Builds run from the Snatchr workspace reuse its existing dedicated test profiles when present. Close other Chrome windows using the dedicated profile before starting a scan.

Open **Settings** to check the saved Facebook or Instagram sign-in. Select **Sign in** beside a signed-out site to open its dedicated Chrome profile. Settings refreshes when sign-in finishes. **Clear data** removes cookies and site storage from that site's Snatchr Chrome profile.

**Start with Windows** is on by default after the first launch. It registers the extracted executable for your Windows account and opens it in the tray on sign-in. If you move the folder, launch Snatchr from its new location to refresh the startup path. Clear the checkbox before removing Snatchr if you want to remove the startup entry.

## Bundled tools

- [yt-dlp 2026.12.12](https://github.com/yt-dlp/yt-dlp/releases/tag/2026.12.12). The release includes the EJS scripts used for YouTube.
- [Deno 2.9.9](https://github.com/denoland/deno/releases/tag/v2.9.9).
- [Playwright Core 1.66.0](https://github.com/microsoft/playwright) drives installed desktop Chrome for Instagram and Facebook Reels.
- [Gyan FFmpeg 9.1 Essentials](https://www.gyan.dev/ffmpeg/builds/). The package includes ffmpeg, ffprobe and the GPLv3 license. Run `ffmpeg -buildconf` to see the bundled binary's configuration. [Source revision for the bundled build](https://github.com/FFmpeg/FFmpeg/commit/74e4393595).

## Build the launcher

Run from the source folder in PowerShell. Keep the bundled tools next to the resulting executable in its tools subfolder.

    $compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
    & $compiler /nologo /target:winexe /optimize+ /win32icon:assets/Snatchr.ico '/resource:assets/Snatchr.ico,Snatchr.ico' '/resource:assets/snatchr.png,Snatchr.png' /out:dist\Snatchr\Snatchr.exe /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Web.Extensions.dll /r:System.Net.Http.dll Snatchr.cs

To prepare Facebook and Instagram browsing when building from source, copy `browser-reels.cjs` into the executable's `tools` folder and install `playwright-core@1.66.0` under that folder's `node_modules`.

## Comments

The Chrome sidebar exports comments from **Facebook Reels**, **Instagram Reels**, **TikTok posts**, and **Reddit threads**.

1. Load the [extension folder](facebook-reels-extension/) as an unpacked extension in `chrome://extensions`. See the [setup instructions](facebook-reels-extension/README.md).
2. Open a supported post and its comments in Chrome. Click the Snatchr toolbar icon to open the sidebar and grant access to that tab.
3. On Facebook Reels, **Load more comments** can open additional batches and visible hidden-comment controls. On Instagram, TikTok, and Reddit, use the site's own controls to load comments and expand replies.
4. Select **Export comments**, choose **JSON**, **HTML**, or **CSV**, and select **Choose save location**.

Exports preserve emoji, display time separately from comment text, and keep replies linked to their parent where the page identifies it. For JSON, open **Comments > Open comments JSON** in the Snatchr app built from this source. HTML opens in a browser, and CSV has a parent-comment ID column for spreadsheets. The export covers comments already shown on the page.

## Build the Windows installer

Extract the portable ZIP into `dist` to populate the bundled tools. Rebuild the launcher, then copy the current README into `dist/Snatchr` and `browser-reels.cjs` into `dist/Snatchr/tools`. Compile the installer with [Inno Setup](https://jrsoftware.org/isinfo.php).

    ISCC.exe /DAppVersion=0.1.0 installer/Snatchr.iss

The installer is written to `dist/Snatchr-Setup-win-x64.exe`.

The installer includes the unpacked Chrome extension folder. For a portable build, copy `facebook-reels-extension` next to `Snatchr.exe`. Build output, browser profiles, local test checkouts, and generated exports are excluded from Git.
