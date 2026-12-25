# فارسی‌ساز کامل و پلاگین راست‌چین بازی Casualties: Unknown (v1.0.3)
# Persian Localization & BepInEx 5 Runtime RTL Mod for Casualties: Unknown

یک پچ کامل بومی‌سازی فارسی (`fa-IR`) به همراه پلاگین اختصاصی **BepInEx 5** که مشکل عدم پشتیبانی موتور بازی (Unity TextMeshPro) از زبان‌های راست‌به‌چپ (RTL)، اتصال حروف، خط‌شکنی منطقی از بالا به پایین، نمایش صحیح اعداد و تگ‌های رنگی، و ترتیب تایپ دیالوگ‌ها را به صورت کامل حل می‌کند.

---

## ✨ ویژگی‌ها / Features
- **ترجمه کامل متون بازی (`FA.json`):** ترجمه روان و بومی‌شده منوها، آیتم‌ها، افکت‌های پزشکی، یادداشت‌ها و دیالوگ‌ها.
- **موتور راست‌چین در لحظه (`CasualtiesFaRtl.dll`):**
  - شکل‌دهی صحیح و اتصال کامل حروف فارسی بدون شکستگی یا کاراکترهای مربعی.
  - خط‌شکنی منطقی پاراگراف‌ها از بالا به پایین و راست به چپ.
  - حفظ کامل تگ‌های رنگی (`<color>`), شفافیت (`<alpha>`), آیکون‌های درون‌متنی (`<sprite>`) و اعداد/واحدها (`mL`, `%`, `u`).
  - سازگاری کامل با جستجوی فارسی در منوی ساخت‌وساز (Crafting).
  - اصلاح ترتیب تایپ شدن دیالوگ‌ها (`Talker`) از بالا به پایین.

---

## 📥 راهنمای نصب (فارسی)

### روش اول: نصب خودکار با برنامه نصب‌کننده (پیشنهادی)
1. از بخش **[Releases](../../releases)** آخرین نسخه فایل نصب‌کننده را دانلود و از حالت فشرده خارج کنید.
2. برنامه `Casualties_FA_Installer.exe` را اجرا کنید (پوشه بازی به صورت خودکار شناسایی می‌شود، یا می‌توانید دستی انتخابش کنید).
3. روی دکمه **«نصب فارسی‌ساز»** کلیک کنید.
4. وارد بازی شوید و از بخش **Language** زبان را روی **فارسی** قرار دهید.

### روش دوم: نصب دستی
1. مطمئن شوید **BepInEx 5 (x64)** روی پوشه اصلی بازی نصب است.
2. محتویات پوشه پچ را در مسیر اصلی بازی (`Casualties Unknown`) کپی و جایگزین (Replace) کنید:
   - `BepInEx/plugins/CasualtiesFaRtl.dll`
   - `CasualtiesUnknown_Data/Lang/FA.json`
3. بازی را اجرا کرده و از منوی زبان‌ها، گزینه **فارسی** را انتخاب کنید.

---

## 📥 Installation Guide (English)
1. Download the latest release package from the **[Releases](../../releases)** tab.
2. Run `Casualties_FA_Installer.exe` for one-click automatic installation (includes **BepInEx 5**, `CasualtiesFaRtl.dll`, and `FA.json`), **OR** manually extract the folders into your `Casualties Unknown` root directory.
3. Launch the game and select **Persian (`FA`)** in the **Language** menu.

---
nexus mod page
https://www.nexusmods.com/scavprototype/mods/1676?tab=files

## 📄 License
Distributed under the MIT License. See `LICENSE` for more information.
