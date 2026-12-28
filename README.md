# AcceleratorThings Revolution

Starting with version **1.7.0**, the mod previously called **Accelerator Things (Reborn)** / **AcceleratorThings_Reborn** is renamed to **AcceleratorThings Revolution**. It is the continuation of the same mod.

**AcceleratorThings Revolution** adds five new kinds of accelerator gadgets to **Slime Rancher 2**:

- **Triaccelerator** — alternates objects travelling through the accelerator path between two separate directions.
- **Upccelerator** — fires objects up at an incline. A button lets you adjust the launch angle between 15°, 30°, 45° and 60°.
- **Vaccelerator** — boosts the speed of objects passing through it and projects a vacuum stream that pulls items off the ground or out of storage.
- **Accelefilter** — a customisable filter ring: the item type shown on its display is sent onto a separate path, and everything else is boosted along the other path.
- **Bigccelerator** — launches large objects at high speed, including the player.

All five accelerator variants can be purchased from the ProntoMart as soon as the Accelerator is unlocked.

## Requirements

- Slime Rancher 2 **1.3.0** (Steam, Windows)
- [MelonLoader](https://github.com/LavaGang/MelonLoader/) **0.7.5**

## Installation

1. Install MelonLoader 0.7.5 for Slime Rancher 2.
2. Copy `AcceleratorThings.dll` into the game's `Mods` folder.
3. Start the game. The mod loads automatically and needs no extra configuration.

This build is for Slime Rancher 2 1.3.0 only; other game versions are not supported.

## Before you update, remove or pick things up

- **Back up your saves before installing, updating or removing the mod.** Reverting to an older version after updating is not recommended. In our test, removing the mod kept the vanilla progress and items, but every gadget added by this mod, along with its blueprints and Pedia entries, disappeared from the save. Once the game has saved without the mod, only a backup brings them back.
- **Picking up an Accelefilter:** In single-player, picking it up returns the displayed items, which drop beside the gadget. In co-op, displayed items are not returned.

## Languages

Gadget names, descriptions and Pedia text are localised into nine languages: English, 简体中文, 日本語, 한국어, Deutsch, Español, Français, Português and Русский. Other game languages fall back to English.

## Multiplayer

Co-op support is partial. When **LYCOREIA** is installed, the mod detects a co-op session and applies safeguards and restrictions. LYCOREIA is optional; single-player does not require it. Single-player has been tested, while **multiplayer is not fully supported or fully verified**.

In a co-op session:

- **Vaccelerator**: the suction switch cannot be toggled; newly placed Vaccelerators stay open with suction on. Items that would normally be destroyed by the vacuum are left untouched.
- **Upccelerator**: the angle button is disabled; the prompt only shows the current angle.
- **Accelefilter**: the Reverse Direction button is unavailable, and displayed items are not returned when the gadget is picked up.
- **Bigccelerator**: only the local player is launched.
- **Keep Ranch Awake**: disabled.

## Keep Ranch Awake

Enabled by default. While at least one gadget from this mod is placed in a ranch region, the mod tries to keep that region awake so ranch production can continue after the player walks away. Disable it with the `KeepRanchAwake` setting. Its effect has not been fully verified, and it is disabled in co-op.

## Credits and origins

- **Author**: **MoorMoonX, originally by Lionmeow**. This mod is based on Lionmeow's AcceleratorThings and continues its development ([Lionmeow/AcceleratorThings](https://github.com/Lionmeow/AcceleratorThings)).
- Original **Accelerator Things** mod and gadget concepts: **Lionmeow** ([Lionmeow/AcceleratorThings](https://github.com/Lionmeow/AcceleratorThings)).
- **AcceleratorThings Revolution** ([MoorMoonX/AcceleratorThings_Revolution](https://github.com/MoorMoonX/AcceleratorThings_Revolution)) is the continuation of the fork formerly called **AcceleratorThings_Reborn**; the name was changed starting with version 1.7.0. It adapts the mod to Slime Rancher 2 1.3.0 and MelonLoader 0.7.5, adds nine-language localisation and the LYCOREIA co-op safeguards.
- Credit to **Atmudia** for helping immensely with the Addressables and shop systems.

## License

This project is licensed under the **GNU General Public License v3.0 (GPL-3.0)**. See [LICENSE](LICENSE) for the full text. Modifications for this fork are Copyright (C) 2026 MoorMoonX and were first made on 2026-12-24; the original work is Copyright (C) Lionmeow.

`AcceleratorThings/LycoreiaClient.cs` is the LYCOREIA SDK client file, Copyright (c) 2026 Rylaix and Kum1te, used under the **MIT License**; see `AcceleratorThings/LycoreiaClient.LICENSE.txt` for the full notice. That MIT notice covers only the SDK file and does not cover LYCOREIA itself.

---

## 中文簡介

**AcceleratorThings Revolution** 自 1.7.0 起由 **AcceleratorThings_Reborn** 更名，是同一模組的延續，為《Slime Rancher 2》加入五種加速器設施：三向加速器（交替分配到兩個方向）、上抛加速器（斜向上發射；可用按鈕在 15°、30°、45°、60° 之間調整發射角度）、真空加速器（加速並以真空吸流吸取物品）、过滤加速器（把展示的物品分流到另一條路線）及大型加速器（可發射大型物件與玩家）。解鎖遊戲中的加速器後，即可在 ProntoMart 購買。

- **適用版本**：Slime Rancher 2 1.3.0（Steam，Windows）、MelonLoader 0.7.5。
- **安裝**：把 `AcceleratorThings.dll` 放進遊戲目錄的 `Mods` 資料夾，啟動遊戲即可，無需額外設定。
- **更新與備份**：更新前請先備份存檔，不建議更新後退回舊版。安裝或移除模組前也請先備份存檔。實測移除後原版進度與物品保留，但本模組的設施、藍圖與百科項目會從存檔消失；遊戲在沒有模組時存過檔後，只能靠備份找回。
- **三向加速器**：交替分配到兩個方向。
- **上抛加速器**：可用按鈕在 15°、30°、45°、60° 之間調整發射角度。
- **收回过滤加速器**：單機收回時，展示物會掉在設施旁；聯機時不返還。
- **語言**：設施名稱、描述與百科文字支援九種語言（英文、簡體中文、日文、韓文、德文、西班牙文、法文、葡萄牙文、俄文），其他語言回退為英文。
- **聯機**：LYCOREIA 為選用，未安裝不影響單機；聯機僅提供有限保護，尚未完整驗證，並非完整支援。聯機時：真空加速器的吸力開關停用（新放置維持開啟、吸力開啟），會被真空消滅的物品不會被消滅；上抛加速器的角度按鈕停用（僅顯示目前角度）；过滤加速器的反轉出入口按鈕停用，收回時展示物不返還；大型加速器只會發射本機玩家；離遠運作停用。
- **離遠運作（Keep Ranch Awake）**：預設開啟。當農場區域內至少有一個本模組設施時，會嘗試讓該區域保持運作，使農場產線在玩家走遠後繼續運作；可用 `KeepRanchAwake` 設定關閉。效果尚未完整驗證，聯機時停用。
- **作者**：MoorMoonX, originally by Lionmeow。本模組基於 Lionmeow 的 AcceleratorThings 繼續開發：https://github.com/Lionmeow/AcceleratorThings
- **來源與授權**：原作 Accelerator Things 由 Lionmeow 製作；本專案原名 AcceleratorThings_Reborn，自 1.7.0 起更名為 AcceleratorThings Revolution（https://github.com/MoorMoonX/AcceleratorThings_Revolution），為同一模組的延續，依 GPL-3.0 授權。本 Fork 的修改由 MoorMoonX 於 2026-12-24 起製作，Copyright (C) 2026 MoorMoonX。`LycoreiaClient.cs` 為 LYCOREIA SDK 檔案，依 MIT 授權（詳見 `AcceleratorThings/LycoreiaClient.LICENSE.txt`，僅涵蓋該 SDK 檔案）。
