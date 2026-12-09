# Tapescript

A simple Windows app for transcribing short audio clips (up to 5 minutes). Built for radio station office PCs: everything runs locally on the CPU, no GPU or internet account needed.

## Features

- Drag and drop (or browse for) MP3, M4A, MP4, WAV, WMA, AAC, FLAC and MOV files, up to 30 minutes each
- **Batch queue:** drop several clips and they're transcribed one after another
- **Line-by-line transcript** that streams in live. Every line is editable while it types.
- **Click a time to play** the original audio from that line, with the current line highlighted
- **Speaker labels:** Speaker 1/2..., renameable per clip, plus a saved list of regular voices
- **Search** within a transcript
- **Corrections list** (e.g. "game cocks" becomes "Gamecocks") and optional removal of ums and uhs
- **History:** every transcript is saved automatically, edits included, and is searchable
- **Exports:** text, Word, PDF, SRT and VTT captions, short captions for social video, and "Copy for web" with formatting
- **Soundbites:** select lines and save just that audio as MP3 or WAV
- Tray icon, optional close-to-tray, and an always-on-top mini window you can drop clips onto
- Windows 11 dark Fluent look. Updates itself from GitHub Releases.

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
