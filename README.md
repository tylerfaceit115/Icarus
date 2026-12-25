# Icarus

My Claude AI app that im workin on

A desktop assistant for Windows that lives in its own little room. It runs on Claude, talks and listens, and can work with files, apps and the screen, asking first when it matters.

- **Voice both ways**, worked out on the PC: say "Icarus" and talk, and interrupt whenever you like
- **One ongoing chat**, with a status pill that shows roughly how far along a job is
- **Asks before acting**, with a plain description of each step and the exact command one click away
- **Scheduled jobs, projects, plug-ins** and a page showing how much of your Claude plan is left
- **Updates itself**: builds, runs its own checks, then swaps to the new version without losing the chat

## What it needs

- Windows 10 or 11. It's written in C# 5 and WPF, and built with the compiler that comes with Windows.
- The Claude Code extension for VS Code, signed in. Icarus uses the engine inside it.
- The speech files, which are too big to include. They go in a `talk` folder: sherpa-onnx 1.13.8 with the Kokoro, Parakeet and Silero models. Without them it still works by typing.

## Building

Run `build.ps1`, or `src\update.ps1` to build, run the checks and switch over.

This was made for one person's PC, so some paths, such as `C:\Users\Alex\J`, are written into the instructions and tests. Change them to suit yours.

## A word of care

Icarus can run commands on your PC. What it may do without asking is decided in `src\Peek.cs`. Read that file before you use it.

This is a personal project, not made or endorsed by Anthropic.