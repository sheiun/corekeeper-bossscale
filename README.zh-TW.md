# CKBossScale：Core Keeper 專用伺服器的固定 Boss 難度 mod

[English](README.md)

Core Keeper 的 Boss 血量會依**整台伺服器**的在線人數調整：`血量 × N^0.6`。這在專用伺服器上常常不是你要的：
- 10 個人在線，只有 2 個人去打 Ghorm，這 2 個人打的是 10 人份的 Ghorm。
- 打到一半其他人下線，Boss 的血量上限就跟著掉下來。
- 想要一台難一點的伺服器也沒辦法，遊戲沒有任何設定或啟動參數可以調整這個。

CKBossScale 是**只裝在伺服器端**的 mod：不管實際有幾個人在線，Boss 血量一律當成**固定人數**在線（預設 16 人）計算。另外還可以額外調整 Boss 傷害、一般怪物血量和一般怪物傷害。

玩家不用裝任何東西。這是 `requiredOn: 2`（只在伺服器）的 mod，沒有新增任何元件、RPC 或物件，原版客戶端照常連線。

> **狀態：實驗性。** 目前在一台正式伺服器上運作，遊戲版本 1.3.1.0-bf08 和 **1.3.1.1-93a1**（1.3.1.1 hotfix），自我測試在兩個版本都全部通過。詳見 [測試狀況](#測試狀況)。

## 遊戲原本的算法
`maxHealth = 初始血量 × (1 + (N^0.6 − 1) × scalingFactor)`。N 是整台伺服器的在線人數，初始血量已經包含困難模式的 ×1.5。

| 在線人數 | 1 | 2 | 4 | 8 | 16 |
|---|---|---|---|---|---|
| Boss 血量（scalingFactor 1） | ×1.00 | ×1.52 | ×2.30 | ×3.48 | ×5.28 |

- 大部分 Boss 的 scalingFactor 是 1.0，Ghorm 是 0.5，蛇形 Boss 的身體節是 0.75。
- 會跟著調整的小怪：蟬（0.45）、核心 Boss 的光球、牆 Boss 的頭和球莖、機器人 Boss 的腳、蜂巢蛋。
- 刷怪平台出來的怪：0.3。
- 一般怪物：不會隨人數調整。

## 安裝
1. 把 `CKBossScale` 資料夾複製到 `<伺服器安裝路徑>/CoreKeeperServer_Data/StreamingAssets/Mods/CKBossScale/`。
2. 重開伺服器。

**Docker（`escaping/core-keeper-dedicated`）**：這個映像每次啟動都會刪掉 `StreamingAssets/Mods`，所以要用唯讀掛載：

```yaml
volumes:
  - ./mods/CKBossScale:/home/steam/core-keeper-dedicated/CoreKeeperServer_Data/StreamingAssets/Mods/CKBossScale:ro
```

## 確認有沒有正常運作
log 裡應該會有 `Successfully compiled CKBossScale`，以及：
```
[CKBossScale] 1 ready ... order=ok order_hit=ok order_hc=ok ver=1.3.1.1-93a1
```
- 三個 `order` 都是 `ok`，代表三個部分都排在正確的位置。
- `-` 代表那個部分的倍率都是 1，所以沒有啟用。

每次 Boss 出生，或實際在線人數改變時，log 會出現一行 `adjust`。

## 設定
設定檔在伺服器**資料夾**（放 `worlds/` 和 `ServerConfig.json` 的那個資料夾）裡的 `mods/CKBossScale/config.ini`。第一次啟動時會自動產生，改完要重開伺服器。

| 設定 | 預設 | 說明 |
|---|---|---|
| `players` | `16` | Boss 血量當成幾個人在線計算（0–100）。`0` = 用實際人數，跟原版一樣。 |
| `boss_health_multiplier` | `1` | Boss 血量的額外倍率。 |
| `boss_damage_multiplier` | `1.5` | Boss（含投射物）對玩家的傷害。 |
| `mob_health_multiplier` | `2.28` | 其他所有怪物的血量。2.28 等於遊戲刷怪平台在 16 人時的倍率。 |
| `mob_damage_multiplier` | `1.25` | 其他怪物（含 Boss 招來的小怪）對玩家的傷害。 |

倍率範圍是 0.1–100，會疊加在困難模式之上。

**預設值是偏難的 16 人設定**，可以依你的團隊調整：

| 方案 | players | boss 傷害 | 怪物血量 | 怪物傷害 |
|---|---|---|---|---|
| 原版（mod 完全不作用） | 0 | 1 | 1 | 1 |
| 只固定 Boss 血量 | 16 | 1 | 1 | 1 |
| 溫和 | 16 | 1 | 1.25 | 1 |
| 推薦 | 16 | 1.25 | 1.5 | 1 |
| 硬核（預設） | 16 | 1.5 | 2.28 | 1.25 |

## 不會改的部分
遊戲裡其他跟實際人數有關的東西都照舊，例如：Boss 招來的小怪數量、Azeos 的石頭數量、Boss 掉落物的數量。護甲、護盾和增益效果照常在傷害倍率之後計算。伺服器上沒有人時什麼都不會執行（遊戲會暫停模擬）。

## 測試狀況
- **自我測試**（[`selftest/`](selftest/)）：在 1.3.1.0-bf08 和 1.3.1.1-93a1 上都是 14/14 通過，涵蓋 Boss 和怪物血量、維持血量百分比、不重複寫入、攻擊傷害和持續傷害。
- **正式伺服器**：
  - 玩家加入時，遊戲會把 Boss 改回 1 人份的血量，mod 會在同一個畫面內改回固定人數的血量，不會來回跳動。
  - `stats` 紀錄顯示，攻擊傷害的調整在實際遊玩時有觸發。
- **還沒在實際遊玩中確認的**：持續傷害那條路徑（目前 `hc_*` 都是 0），以及玩家實際受到的傷害數字。

## 限制
- 綁定遊戲版本：它用到遊戲內部的系統。遊戲更新後如果編譯失敗，mod 不會載入，遊戲照原版運作。如果 `ready` 那行不是 `ok`，就代表那個部分失效了。更新後請檢查。
- `players` 是整台伺服器共用的設定，不能分區域或分隊伍。

## 授權
[MIT](LICENSE)
