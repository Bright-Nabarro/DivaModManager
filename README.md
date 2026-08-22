# DivaModManager

This repository is forked from [enomoto-r02's DivaModManager](https://github.com/enomoto-r02/DivaModManager-by-Enomoto), which is based on [TekkaGB's original DivaModManager](https://github.com/TekkaGB/DivaModManager).

This fork focuses specifically on improving compatibility with Steam Deck and SteamOS, particularly Game Mode under Wine/Proton.

## Changes in This Fork

- Fixed UI flickering in the Manage Mods view when using the Steam Deck trackpad as a mouse. Wine-specific drag-and-drop visual effects and unstable hover-driven interactions were removed to prevent repeated redraws.
- Fixed difficult or rebounding scrolling in SteamOS Game Mode, including mouse-wheel emulation and scrollbar dragging. The application now uses pixel-based scrolling and a Wine-compatible WPF rendering path.
