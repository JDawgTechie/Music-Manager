![GitHub Release Downloads](https://img.shields.io/github/downloads/JDawgTechie/Music-Manager/total?color=a855f7&labelColor=1e293b)

# Music Manager

Music Manager is a Windows app for standardizing embedded album covers, filling in missing artwork, editing music tags, and converting audio collections to MP3.

## Features

- **Standardize album thumbnails across your library.** If covers show up for some albums on your car stereo or portable player and disappear for others, set the artwork format and maximum dimensions that device accepts. For example, choose Baseline JPEG and a 500 × 500 pixel limit for a player that requires those settings. Music Manager scans your library, shows what each cover needs, and fixes the selected files or the entire list. It keeps the original proportions and leaves smaller covers at their existing size.
- **Find and manage missing artwork.** The **Files Without Album Art** list shows tracks without an embedded cover. Drop an image onto one track or a selected group to embed it in each file. You can also replace or remove existing covers.
- **Edit music tags individually or in batches.** Update artist, title, album, track and disc numbers, year, genre, album artist, composer, and more. Add extra fields where supported. In a batch, fields with different values keep their individual values unless you edit them.
- **Browse and rename tracks.** Scan a folder and its subfolders, sort the **All Music** list by tags, rename a selected file with **F2**, and review files the scanner could not read.
- **Convert MP3, FLAC, M4A, M4B, WAV, AIF, AIFF, OGG, OGA, Opus, WMA, APE, WavPack (WV), DSF, Musepack (MPC), and AAC to MP3.** Choose variable, constant, or average bitrate and set how many files to convert in parallel. Follow the progress of each file. Music Manager transfers tags and artwork and verifies the MP3 before replacing the source.
- **Open selected tracks from File Explorer.** Register the **Music Manager** right-click command to open one file or a group directly.

![Music Manager showing album covers to fix, tracks without artwork, and the music library](docs/images/music-manager.png)

*Example library with covers to resize and tracks missing embedded artwork.*

## Download

Get the Windows ZIP from the [Releases page](https://github.com/JDawgTechie/Music-Manager/releases/latest). Extract it to a folder you want to keep, then open `Music Manager.exe`. The release includes `SHA256SUMS.txt` for verifying the downloads. FFmpeg and ffprobe can be installed separately through **Settings → Tools**.

## Usage

1. Open **Settings** and choose your library under **Source Folder**. A blank field uses the folder containing Music Manager. **Rescan** refreshes the list.
2. Under **Album Art**, set the maximum width and height and choose **Baseline JPEG** or **PNG**. Review the **Current** and **After Fix** columns, then click **Fix Album Art**. With no files selected in that list, the button processes the entire list.
3. To add a cover, select the tracks in **Files Without Album Art** and drop an image onto the selection. To edit metadata, select tracks under **All Music** and choose **Edit Tags**.
4. To convert audio, configure the bitrate under **Settings → MP3 Conversion**. Under **Settings → Tools**, you can set the FFmpeg and ffprobe folders separately. Music Manager fills blank fields when it finds existing tools. Select **Install Tools** to install any missing tools, with the Music Manager folder as the default for each blank field. Select tracks in **All Music** and click **Convert**.
5. To open files from Explorer, click **Register** under **Settings → File Explorer**. Select one or more audio files, right-click, and choose **Music Manager**. On Windows 11, look under **Show more options**.

### Audio formats for MP3 conversion

Music Manager scans `.mp3`, `.flac`, `.m4a`, `.m4b`, `.wav`, `.aif`, `.aiff`, `.ogg`, `.oga`, `.opus`, `.wma`, `.ape`, `.wv`, `.dsf`, `.mpc`, and `.aac` files. A file must be readable by Music Manager and contain exactly one audio stream that FFmpeg can decode. You can also re-encode existing MP3s with new bitrate settings.

**Conversion replaces the source.** The verified MP3 is saved in the same folder under the same base name. Keep a separate copy if you want to retain the original, especially for lossless formats such as FLAC or WAV. If a separate MP3 already exists at the destination, Music Manager reports the conflict and keeps the existing files.

## Requirements

### Requirements to run the application

- Windows 10 or Windows 11 with [.NET Framework 4.8](https://dotnet.microsoft.com/download/dotnet-framework/net48) or later.
- Write access and enough free space alongside the source files when saving artwork, editing tags, or converting audio.
- For MP3 conversion, FFmpeg with the `libmp3lame` encoder and ffprobe in the same folder. Installing the tools through Music Manager requires 64-bit Windows and an internet connection.

### Requirements to build the application

- Windows with [Visual Studio](https://visualstudio.microsoft.com/) that supports `.slnx` solutions and C# 12, with the **.NET desktop development** workload.
- The **.NET Framework 4.8 targeting pack**, available from the Visual Studio Installer or the [.NET Framework 4.8 Developer Pack](https://dotnet.microsoft.com/download/dotnet-framework/net48).
- NuGet access or a local NuGet cache containing `TagLibSharp` 2.3.0.

## Build from source

Open `Music Manager.slnx` in Visual Studio, select **Release** and **Any CPU**, and build the solution. The executable appears in `Music Manager/bin/Release`.

The standard build uses the included native Explorer helpers. To rebuild them separately, run `Music Manager/Explorer/BuildExplorer.ps1` with the path to the LLVM-MinGW C++ compiler.

## Licenses

Music Manager is licensed under the [MIT License](LICENSE). Open **Settings → Third-Party Licenses** for the license and bundled component notices.

Music Manager bundles TagLibSharp 2.3.0 under the [GNU LGPL 2.1 or later](Music%20Manager/TagLibSharp.LICENSE.txt). The release includes the [matching TagLibSharp source](https://github.com/JDawgTechie/Music-Manager/releases/download/v1.0.0/TagLibSharp-2.3.0-source.zip). To use a compatible replacement, place `TagLibSharp.dll` next to `Music Manager.exe`.

The bundled Explorer helper includes [LLVM and MinGW-w64 runtime components](Music%20Manager/Explorer/Embedded/RuntimeLicenses.txt). See the [third-party notices](Music%20Manager/ThirdPartyNotices.txt) for details.

FFmpeg and ffprobe are developed by the [FFmpeg project](https://ffmpeg.org/). When you choose **Install Tools**, Music Manager downloads Gyan Doshi’s Windows builds directly from [his GitHub releases](https://github.com/GyanD/codexffmpeg/releases). These builds are licensed under [GPLv3](https://opensource.org/license/gpl-3.0). Music Manager adds folders to your user PATH only when it downloads and installs tools into them.
