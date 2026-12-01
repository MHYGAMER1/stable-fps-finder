# Stable FPS Finder v0.2.0

**By @MHYGAMER1**

Compare FPS caps with your own gameplay recordings. Stable FPS Finder measures frame-time consistency, 1% Low FPS, and detected stutter events, then recommends a cap from your tests. The recommended cap is the limit to set. The measured average is what the game actually achieved.

## Download and run on Windows

1. Download **[Stable-FPS-Finder-v0.2.0.zip](https://github.com/MHYGAMER1/stable-fps-finder/releases/tag/v0.2.0)** from the release's Assets and extract it.
2. Run **Start Capture Preview.exe**. It opens the interface in your browser. Keep its console window open while you use live capture.
3. The interface opens in Arabic. Select **English** at the top to switch languages. HTML reports use the selected language.

## Record and compare

1. Start a game. Select it from **Open game**, or select **Refresh list** if it is missing. You can also enter its executable name manually.
2. Set a cap in the game or your usual limiter, then enter the same cap in Stable FPS Finder. Select **Start recording** and return to the game within five seconds.
3. If Windows denies access, select **Retry with administrator approval**. After approving the bundled capture helper, return to the game within ten seconds. The browser and main launcher run at normal privilege.
4. Play a repeatable scene for 30 seconds. The capture appears in the comparison automatically. Repeat at a different cap using the same scene and settings, then select **Save HTML report**.

Live capture requires **Windows 11 22H2 or later, x64**, and records DXGI presentation timing from Windows. The test measures when the game presents frames. Displayed FPS and generated-frame timing can differ. We verified the capture-to-recommendation workflow with Phantom Blade Zero.

The capture helper is included in the ZIP. FrameView, PresentMon, and Node.js are unnecessary for running the app. The launcher opens a loopback-only interface. Measurements stay on your PC. Close the launcher when you finish. The tool does not change game settings, drivers, or clocks.

## Import CSV or try a demo

Open **index.html** directly in your browser to use CSV import and the demo. Sample captures at 40, 60, and 90 FPS produce an expected recommendation of 60 FPS. You can also import the three **samples/** files manually and enter the cap shown in each filename.

## Build the Windows launcher from source

From PowerShell in the repository root, use the .NET Framework compiler included on supported Windows systems.

~~~powershell
$csc = Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
& $csc /nologo /target:winexe /optimize+ /platform:x64 '/out:native/Stable FPS Capture Helper.exe' native/DxgiProbe.cs
& $csc /nologo /target:exe /main:Preview /optimize+ /platform:x64 /reference:System.Web.Extensions.dll '/out:Start Capture Preview.exe' native/Preview.cs native/CaptureBroker.cs native/DxgiProbe.cs
~~~

## CSV format

Each row represents one frame, in chronological order. Frame times must be in milliseconds.

~~~csv
FPS,Frame Time (ms)
60.000,16.667
58.241,17.170
61.350,16.300
~~~

- The importer accepts comma-, semicolon-, and tab-delimited files encoded as UTF-8 or as UTF-16 with a byte-order mark.
- The **FPS** column is optional. The tool computes FPS metrics from frame times.
- The importer accepts **MsBetweenPresents** for a single process and swap chain. A leading zero in this column is skipped if FPS is absent or zero.
- Capture duration is the sum of frame times. Each run needs at least **15 seconds and 300 frames** to enter the comparison.
- The tool accepts up to 24 captures per session, with a 16 MiB limit per file.

## How caps are compared

| Metric | Calculation |
| --- | --- |
| Average FPS | Frame count divided by capture duration in seconds |
| 1% Low | 1,000 divided by the mean frame time of the slowest 1% of frames. The frame count is rounded up. |
| P99 | The 99th-percentile frame time, calculated using the nearest-rank method |
| Frame-time spread | Population standard deviation of frame times in milliseconds |
| Stutter events | A frame is flagged when its time is at least 1.5× the median of the previous 30 frames and at least 6 ms above that median. With fewer than six previous frames, the tool uses the full capture median. Consecutive flagged frames count as one event. |

For each FPS cap, the tool takes the median of each metric across its eligible runs. It then keeps caps within two events per minute of the lowest detected stutter rate, within 0.10 of the best P99-to-median frame-time ratio among the remaining caps, and within five percentage points of the best 1% Low-to-average FPS ratio among the remaining caps. The highest measured average FPS wins, with 1% Low as the first tie-breaker.

These thresholds are experimental. Use matching scenes and settings across captures so the comparison reflects the FPS caps you tested.

## Project files and tests

- **index.html** holds the browser interface.
- **src/analysis.js** handles CSV parsing, metrics, and cap comparison.
- **src/app.js** controls the interface, charts, and report export.
- **src/i18n.js** contains the interface and report translations.
- **src/demo.js** generates sample captures.
- **samples/** contains sample CSVs for manual import.
- **tests/analysis.test.js** contains the automated analysis tests.

Run the tests from the project folder with Node.js 20 or later.

~~~powershell
node --test tests/analysis.test.js
~~~

## License

Stable FPS Finder is free and open source under the [MIT License](LICENSE).

