# Tapescript

A simple Windows app for transcribing short audio clips (up to 5 minutes). Built for radio station office PCs: everything runs locally on the CPU, no GPU or internet account needed.

## Features

- Drag and drop (or browse for) MP3, M4A, MP4, WAV, WMA, AAC, FLAC and MOV files
- Three accuracy levels: Fast, Balanced (default) and Best
- "Names & words to watch for" box to help with player names, hosts and show names
- Copy the transcript, or save it as `.txt` or `.srt` captions, with optional timestamps
- Windows 11 look that follows the system light/dark setting
- Updates itself from GitHub Releases

## Installing

Download `Tapescript-win-Setup.exe` from the latest [release](https://github.com/JoshCohen803/tapescript-app/releases/latest) and run it. It installs for the current user, so admin rights aren't needed, and adds a Start menu shortcut.

The first transcription with each accuracy level downloads that model once (about 60 MB for Fast, 190 MB for Balanced, 550 MB for Best). Models are stored in `%LocalAppData%\TapescriptData\models`.

## Publishing an update

1. Push your changes to `main`. The **Build** workflow checks that the app compiles.
2. Change the number in `version.txt` (for example `0.2.0`) and push it to `main`. You can also go to **Actions → Release → Run workflow** on GitHub and enter the version. Either way, it must be higher than the last release.
3. The workflow builds the installer and publishes the GitHub release. Installed copies show an **Update & restart** banner the next time they open.

## Tech

- .NET 10 WPF with the built-in Fluent theme
- [Whisper.net](https://github.com/sandrohanea/whisper.net) (whisper.cpp) for transcription
- Windows Media Foundation (via NAudio) for decoding audio, so ffmpeg isn't needed
- [Velopack](https://velopack.io) for the installer and updates
