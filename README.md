<p align="center">
  <img src="app/src/main/res/mipmap-xxxhdpi/ic_vintage_story_art.png" width="80" alt="Значок Vintage Story Android">
</p>

<h1 align="center">Vintage Story Android</h1>

<p align="center">
  Неофициальный порт Vintage Story на Android с управлением под сенсорный экран.
</p>

<p align="center">
  <a href="docs/BUILD.md">Сборка из исходников</a>
  · <a href="https://t.me/Ryazhenkacfw">Telegram</a>
</p>

![Берёзовая роща во время автобега на Android](docs/screenshots/woodland-sprint.webp)

## Как начать

1. Для установки нужен Android 7+ и процессор ARM64.
2. При первом запуске дождитесь распаковки. Для одиночной игры выберите локальный профиль.
3. Кнопки можно переместить под свой хват. Откройте шестерёнку в главном меню, измените раскладку и нажмите «Сохранить и выйти».

Настройки графики можно менять в игре. Новый профиль стартует с пресетом «Минимум».

## Сенсорное управление

| Действие | Жест |
| --- | --- |
| Ходьба и бег | Левый джойстик. Потяните дальше вперёд, чтобы включить автобег. Коснитесь джойстика, чтобы остановиться. |
| Камера | Проведите пальцем по правой части экрана. |
| Блоки и бой | Короткое касание ставит блок или атакует цель. Удержание позволяет копать. |
| Инвентарь | Один палец нажимает и перетаскивает предметы. Два пальца прокручивают списки. |
| Карта | Коснитесь мини-карты, чтобы открыть большую. |

## Кадры с телефона

| Берёзовый берег | Инвентарь и крафт |
| --- | --- |
| [![Берёзовый берег с видом на воду](docs/screenshots/birch-shore.webp)](docs/screenshots/birch-shore.webp) | [![Открытый инвентарь с сеткой крафта](docs/screenshots/inventory.webp)](docs/screenshots/inventory.webp) |

Снято на POCO X8 Pro Max. Для кадров автобега и инвентаря использовались рендер 75% и дальность обзора 96 блоков.

## Сборка и обратная связь

Для сборки нужна собственная копия Vintage Story. Android-загрузчик и управление находятся в `app/`, оконный слой — в `glfw/`, игровой хост и локальные профили — в `managed/`. [Инструкция по сборке](docs/BUILD.md)

При сбое укажите модель телефона, версию Android и текст ошибки. [Сообщить в Issues](https://github.com/Dimasick-git/Vintage-Story-Android/issues/new)

---

**Dimasick-git** — Android-порт. **Anego Studios** — оригинальная игра. [Vintage Story](https://www.vintagestory.at/) · [VSMobile](https://github.com/VSMobile/dnbootstrap) · [MojoLauncher GLFW](https://github.com/MojoLauncher/glfw) · [LTW](https://github.com/MojoLauncher/LTW)
