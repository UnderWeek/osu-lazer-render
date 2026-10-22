import QtQuick
import QtQuick.Controls
import QtQuick.Controls.Material
import QtQuick.Layouts
import QtQuick.Dialogs
import QtMultimedia

ApplicationWindow {
    id: win
    width: 1280
    height: 800
    minimumWidth: 1000
    minimumHeight: 680
    visible: true
    title: "osu! lazer render"
    color: Theme.background

    Material.theme: Theme.dark ? Material.Dark : Material.Light
    Material.accent: Theme.primary
    Material.primary: Theme.primary
    Material.background: Theme.background

    // adapt the right column to short windows so that the render card stays reachable
    readonly property bool compact: height < 740
    Component.onCompleted: Theme.dark = backend.darkTheme

    property int section: 0
    // lets tests / scripts switch the theme
    property bool useLightTheme: !Theme.dark
    onUseLightThemeChanged: Theme.dark = !useLightTheme
    readonly property bool vertical: backend.settings.Vertical === true
    readonly property bool customQuality: backend.settings.Quality === "Custom"
    readonly property bool cursorTrail: backend.settings.CursorTrailStyle !== "Skin"
    readonly property bool cursorGlow: backend.settings.CursorGlow === true

    // ------------------------------------------------------------------ top app bar
    header: ToolBar {
        implicitHeight: 64
        background: Rectangle {
            color: Theme.bar
            Rectangle { anchors.bottom: parent.bottom; width: parent.width; height: 1; color: Theme.outline }
        }
        RowLayout {
            anchors { fill: parent; leftMargin: 24; rightMargin: 16 }
            spacing: 16
            Rectangle {
                width: 32; height: 32; radius: 10; color: Theme.seed
                Label { anchors.centerIn: parent; text: "o!"; font.pixelSize: 15; font.weight: Font.Bold; color: "#4A0025" }
            }
            Label { text: "osu! lazer render"; font.pixelSize: 22; color: Theme.fgSurface }
            Item { Layout.fillWidth: true }
            M3Button {
                variant: "icon"
                icon_: Theme.dark ? Icons.light_mode : Icons.dark_mode
                iconSize: 24
                onClicked: { Theme.dark = !Theme.dark; backend.darkTheme = Theme.dark }
                ToolTip.visible: hovered
                ToolTip.delay: 500
                ToolTip.text: Theme.dark ? "Светлая тема" : "Тёмная тема"
            }
        }
    }

    // ------------------------------------------------------------------ body
    RowLayout {
        anchors { fill: parent; margins: 16 }
        spacing: 16

        // navigation rail
        ColumnLayout {
            Layout.alignment: Qt.AlignTop
            Layout.preferredWidth: 80
            spacing: 8
            Repeater {
                model: [
                    { glyph: Icons.movie, label: "Видео" },
                    { glyph: Icons.wallpaper, label: "Фон" },
                    { glyph: Icons.palette, label: "Скин" },
                    { glyph: Icons.dashboard, label: "HUD" },
                    { glyph: Icons.music_note, label: "Звук" },
                    { glyph: Icons.smartphone, label: "Shorts" },
                    { glyph: Icons.mouse, label: "Курсор" }
                ]
                RailButton {
                    required property var modelData
                    required property int index
                    glyph: modelData.glyph
                    label: modelData.label
                    selected: win.section === index
                    onClicked: win.section = index
                }
            }
            Item { Layout.fillHeight: true }
        }

        // settings panel
        Rectangle {
            Layout.preferredWidth: 372
            Layout.minimumWidth: 340
            Layout.fillHeight: true
            radius: Theme.radiusCard
            color: Theme.card
            border.color: Theme.outline
            border.width: 1

            ColumnLayout {
                anchors.fill: parent
                spacing: 0
                ColumnLayout {
                    Layout.fillWidth: true
                    Layout.margins: 16
                    Layout.bottomMargin: 8
                    spacing: 0
                    Label {
                        text: ["Видео", "Фон", "Скин", "HUD", "Звук", "Вертикальный режим", "Курсор"][win.section]
                        font.pixelSize: 18; font.weight: Font.Medium; color: Theme.fgSurface
                    }
                    Label {
                        text: ["Разрешение, кодек, интро", "Затемнение, размытие, сториборд", "Оформление игры", "Элементы интерфейса", "Громкость и панорама", "Формат Shorts / Reels", "Шлейф, свечение, клики (не зависит от скина)"][win.section]
                        font.pixelSize: 12; color: Theme.fgSurfaceVariant
                    }
                }
                ScrollView {
                    id: settingsScroll
                    Layout.fillWidth: true
                    Layout.fillHeight: true
                    contentWidth: availableWidth
                    clip: true
                    ColumnLayout {
                        width: settingsScroll.availableWidth - 32
                        x: 16
                        spacing: 4

                        // ---- Видео
                        ColumnLayout {
                            visible: win.section === 0
                            Layout.fillWidth: true
                            spacing: 4
                            SettingNumber { key: "Width"; label: "Ширина"; from: 64; to: 16384; suffix: "px" }
                            SettingNumber { key: "Height"; label: "Высота"; from: 64; to: 16384; suffix: "px" }
                            SettingCombo {
                                key: "Fps"; label: "Кадров в секунду"
                                options: [{ text: "30", value: "30" }, { text: "60", value: "60" }, { text: "120", value: "120" }, { text: "144", value: "144" }, { text: "240", value: "240" }]
                            }
                            SettingCombo {
                                key: "Quality"; label: "Качество"
                                options: [{ text: "Компактное — самые маленькие файлы", value: "Compact" }, { text: "Сбалансированное (рекомендуется)", value: "Balanced" }, { text: "Высокое — почти без потерь", value: "High" }, { text: "Своё (CRF)", value: "Custom" }]
                            }
                            SettingCombo {
                                key: "Codec"; label: "Кодек"
                                options: [{ text: "H.264 — работает везде", value: "H.264" }, { text: "HEVC (H.265) — файлы меньше примерно на 40%, кодируется медленнее", value: "HEVC" }]
                            }
                            SettingCombo {
                                key: "Encoder"; label: "Энкодер"
                                options: [{ text: "Программный (libx264 / libx265) — маленькие файлы", value: "libx264" }, { text: "Аппаратный (VideoToolbox) — быстро, файлы больше", value: "h264_videotoolbox" }]
                            }
                            SettingNumber { visible: win.customQuality; key: "Crf"; label: "CRF"; description: "меньше — лучше и больше; для H.264 18 ≈ без потерь, для HEVC ~21"; from: 0; to: 51 }
                            SettingSwitch { key: "SkipIntro"; label: "Пропустить интро"; description: "Старт за ~1 с до первого объекта, как кнопка SKIP" }
                        }

                        // ---- Фон
                        ColumnLayout {
                            visible: win.section === 1
                            Layout.fillWidth: true
                            spacing: 4
                            SettingSlider { key: "BackgroundDim"; label: "Затемнение фона"; percent: true }
                            SettingSlider { key: "BackgroundBlur"; label: "Размытие фона"; percent: true }
                            SettingSwitch { key: "BackgroundParallax"; label: "Параллакс фона"; description: "Фон смещается за курсором реплея (только osu!standard)" }
                            SettingSlider { key: "BackgroundParallaxAmount"; label: "Сила параллакса"; percent: true }
                            SettingSwitch { key: "ShowStoryboard"; label: "Сториборд" }
                            SettingSwitch { key: "ShowVideo"; label: "Видео карты"; description: "Включает сториборд, файл копируется из библиотеки" }
                            SettingSwitch { key: "BeatmapSkins"; label: "Скины из карты" }
                            SettingSwitch { key: "BeatmapColours"; label: "Цвета комбо из карты" }
                            SettingSwitch { key: "BeatmapHitsounds"; label: "Хитсаунды из карты" }
                            SettingSwitch { key: "LightenDuringBreaks"; label: "Светлее во время перерывов" }
                            SettingSwitch { key: "FadePlayfieldWhenHealthLow"; label: "Затухание при низком HP" }
                        }

                        // ---- Скин
                        ColumnLayout {
                            visible: win.section === 2
                            Layout.fillWidth: true
                            spacing: 4
                            SettingCombo {
                                key: "Skin"; label: "Скин"
                                busy: backend.skinsLoading
                                options: {
                                    var r = []
                                    for (var i = 0; i < backend.skins.length; ++i)
                                        r.push({ text: backend.skins[i].label, value: backend.skins[i].name })
                                    return r
                                }
                            }
                            Label {
                                Layout.fillWidth: true
                                wrapMode: Text.Wrap
                                text: backend.skinsLoading ? "Загружаю список скинов из библиотеки osu!…" : backend.skins.length + " скинов в библиотеке"
                                color: Theme.fgSurfaceVariant
                                font.pixelSize: 12
                            }
                            SectionHeader { text: "ПРОЧЕЕ" }
                            SettingSwitch { key: "UseUserSettings"; label: "Брать остальное из game.ini"; description: "Размытие, HUD, курсор — как в вашей игре (game.ini, только чтение)" }
                        }

                        // ---- HUD
                        ColumnLayout {
                            visible: win.section === 3
                            Layout.fillWidth: true
                            spacing: 4
                            Item {
                                Layout.fillWidth: true
                                implicitHeight: 48
                                RowLayout {
                                    anchors { left: parent.left; right: parent.right; verticalCenter: parent.verticalCenter }
                                    spacing: 16
                                    ColumnLayout {
                                        spacing: 0
                                        Layout.fillWidth: true
                                        Label { text: "Скрыть всё"; color: Theme.fgSurface; font.pixelSize: 14; font.bold: true }
                                        Label { text: "Полностью убрать интерфейс (HUDVisibilityMode = Never)"; color: Theme.fgSurfaceVariant; font.pixelSize: 12; Layout.fillWidth: true; wrapMode: Text.WordWrap }
                                    }
                                    Switch {
                                        checked: backend.settings.HUDVisibilityMode === "Never"
                                        onToggled: backend.setSetting("HUDVisibilityMode", checked ? "Never" : "Always")
                                    }
                                }
                            }
                            SettingCombo {
                                key: "HUDVisibilityMode"; label: "Отображение HUD"
                                options: [{ text: "Всегда", value: "Always" }, { text: "Скрыть во время игры", value: "HideDuringGameplay" }, { text: "Никогда", value: "Never" }]
                            }
                            SectionHeader { text: "ЭЛЕМЕНТЫ ИНТЕРФЕЙСА" }
                            SettingSwitch { key: "ShowLeaderboard"; label: "Панель счёта слева" }
                            SettingSwitch { key: "ShowKeyCounter"; label: "Счётчик клавиш" }
                            SettingSwitch { key: "ShowHealthDisplay"; label: "Полоска здоровья" }
                            SettingSwitch { key: "ShowScoreCounter"; label: "Счёт" }
                            SettingSwitch { key: "ShowAccuracyCounter"; label: "Точность" }
                            SettingSwitch { key: "ShowComboCounter"; label: "Комбо" }
                            SettingSwitch { key: "ShowPerformanceCounter"; label: "Счётчик PP" }
                            SettingSwitch { key: "ShowHitErrorMeter"; label: "Hit error meter" }
                            SettingSwitch { key: "ShowSongProgress"; label: "Полоска прогресса песни" }
                            SettingSwitch { key: "ShowModDisplay"; label: "Иконки модов" }
                            SettingSwitch { key: "ShowJudgementCounter"; label: "Счётчик оценок"; description: "Количество 300 / 100 / 50 / миссов" }
                            SettingSwitch { key: "ShowBpmCounter"; label: "Счётчик BPM" }
                            SettingSwitch { key: "ShowClicksPerSecond"; label: "Клики в секунду" }
                            SettingSwitch { key: "ShowPlayerAvatar"; label: "Аватар и флаг игрока" }
                            SettingSwitch { key: "ShowUnstableRate"; label: "Unstable rate" }
                            SectionHeader { text: "ГЕЙМПЛЕЙ" }
                            SettingSwitch { key: "SnakingInSliders"; label: "Слайдеры вползают"; description: "Snaking in" }
                            SettingSwitch { key: "SnakingOutSliders"; label: "Слайдеры уползают"; description: "Snaking out" }
                            SettingSwitch { key: "ShowJudgements"; label: "Надписи 300 / 100 / 50 / miss" }
                            SettingSwitch { key: "HitAnimations"; label: "Анимации попаданий"; description: "Исчезновение кругов при попадании" }
                            SettingSwitch { key: "ShowCursorTrail"; label: "Шлейф курсора скина" }
                            SettingSwitch { key: "ShowCursorRipples"; label: "Круги от курсора при нажатии" }
                            SettingCombo {
                                key: "PlayfieldBorderStyle"; label: "Рамка игрового поля"
                                options: [{ text: "Нет", value: "None" }, { text: "Углы", value: "Corners" }, { text: "Полная", value: "Full" }]
                            }
                            SectionHeader { text: "КУРСОР" }
                            SettingSwitch { key: "HitLighting"; label: "Подсветка попаданий" }
                            SettingSlider { key: "GameplayCursorSize"; label: "Размер курсора"; from: 0.1; to: 2; stepSize: 0.05; decimals: 2 }
                            SettingSwitch { key: "AutoCursorSize"; label: "Курсор по размеру кругов" }
                        }

                        // ---- Звук
                        ColumnLayout {
                            visible: win.section === 4
                            Layout.fillWidth: true
                            spacing: 4
                            SettingSlider { key: "MusicVolume"; label: "Музыка"; percent: true }
                            SettingSlider { key: "HitsoundVolume"; label: "Хитсаунды"; percent: true }
                            SettingSlider { key: "PositionalHitsoundsLevel"; label: "Панорама хитсаундов"; percent: true }
                            SettingSlider { key: "MasterVolume"; label: "Общее усиление"; from: 0; to: 3; stepSize: 0.05; decimals: 2 }
                        }

                        // ---- Вертикальный режим
                        ColumnLayout {
                            id: vertPage
                            visible: win.section === 5
                            Layout.fillWidth: true
                            spacing: 4
                            SettingSwitch { key: "Vertical"; label: "Вертикальный режим"; description: "Размытый фон + видео по центру" }
                            ColumnLayout {
                                Layout.fillWidth: true
                                spacing: 4
                                enabled: win.vertical
                                opacity: win.vertical ? 1 : 0.5
                                SettingNumber { key: "VerticalWidth"; label: "Ширина"; from: 64; to: 8192; suffix: "px" }
                                SettingNumber { key: "VerticalHeight"; label: "Высота"; from: 64; to: 8192; suffix: "px" }
                                SettingNumber { key: "VerticalBlurSigma"; label: "Размытие фона (sigma)"; isInt: false; from: 0; to: 500 }
                                SectionHeader { text: "КАРТИНКА-ОВЕРЛЕЙ" }
                                SettingText { key: "VerticalImage"; label: "PNG с прозрачностью"; placeholder: "не выбрана"; onBrowse: imageDialog.open() }
                                SettingNumber { key: "VerticalImageGap"; label: "Зазор над видео"; from: 0; to: 8192; suffix: "px" }
                                SettingNumber { key: "VerticalImageMaxWidth"; label: "Ширина (0 = ширина кадра)"; from: 0; to: 8192; suffix: "px" }
                                SettingNumber { key: "VerticalImageFadeInStart"; label: "Появление — старт"; isInt: false; from: 0; to: 3600; suffix: "с" }
                                SettingNumber { key: "VerticalImageFadeInDuration"; label: "Появление — длит."; isInt: false; from: 0; to: 3600; suffix: "с" }
                                SettingNumber { key: "VerticalImageFadeOutStart"; label: "Исчезновение — старт"; isInt: false; from: 0; to: 3600; suffix: "с" }
                                SettingNumber { key: "VerticalImageFadeOutDuration"; label: "Исчезновение — длит."; isInt: false; from: 0; to: 3600; suffix: "с" }
                                SectionHeader { text: "ПЛАВНОЕ НАЧАЛО / КОНЕЦ" }
                                SettingNumber { key: "VerticalFadeIn"; label: "Fade-in видео и звука"; isInt: false; from: 0; to: 3600; suffix: "с" }
                                SettingNumber { key: "VerticalFadeOut"; label: "Fade-out видео и звука"; isInt: false; from: 0; to: 3600; suffix: "с" }
                            }
                        }

                        // ---- Курсор
                        ColumnLayout {
                            visible: win.section === 6
                            Layout.fillWidth: true
                            spacing: 4
                            SettingCombo {
                                key: "CursorTrailStyle"; label: "Шлейф курсора"
                                options: [{ text: "Из скина (без изменений)", value: "Skin" }, { text: "Радужный", value: "Rainbow" }, { text: "Один цвет", value: "Color" }]
                            }
                            ColumnLayout {
                                Layout.fillWidth: true
                                spacing: 4
                                enabled: win.cursorTrail
                                opacity: win.cursorTrail ? 1 : 0.5
                                SettingSlider { key: "CursorTrailLength"; label: "Длина шлейфа, мс"; from: 50; to: 1500; stepSize: 10; decimals: 0 }
                                SettingSlider { key: "CursorTrailSize"; label: "Толщина шлейфа, px"; from: 4; to: 100; stepSize: 1; decimals: 0 }
                                SettingText { key: "CursorTrailColor"; label: "Цвет шлейфа (для «Один цвет»)"; placeholder: "#FF66AA"; browsable: false; swatch: true }
                            }
                            SectionHeader { text: "СВЕЧЕНИЕ" }
                            SettingSwitch { key: "CursorGlow"; label: "Свечение вокруг курсора"; description: "Мягкое аддитивное гало" }
                            ColumnLayout {
                                Layout.fillWidth: true
                                spacing: 4
                                enabled: win.cursorGlow
                                opacity: win.cursorGlow ? 1 : 0.5
                                SettingText { key: "CursorGlowColor"; label: "Цвет свечения"; placeholder: "#FF66AA"; browsable: false; swatch: true }
                                SettingSlider { key: "CursorGlowSize"; label: "Размер свечения, px"; from: 20; to: 400; stepSize: 1; decimals: 0 }
                            }
                            SectionHeader { text: "КЛИКИ" }
                            SettingSwitch { key: "CursorClickRipple"; label: "Волна при клике"; description: "Кольцо расходится от курсора за 400 мс" }
                            SettingSwitch { key: "CursorClickPulse"; label: "Пульс при клике"; description: "Свечение вспыхивает 1.3x и затухает за 150 мс" }
                        }
                        Item { Layout.preferredHeight: 8 }
                    }
                }
                Rectangle { Layout.fillWidth: true; height: 1; color: Theme.outline }
                RowLayout {
                    Layout.fillWidth: true
                    Layout.margins: 12
                    spacing: 8
                    M3Button {
                        text: "Сбросить"
                        variant: "text"
                        icon_: Icons.restart_alt
                        onClicked: backend.loadSettings()
                        ToolTip.visible: hovered; ToolTip.delay: 700
                        ToolTip.text: "Перечитать render-settings.ini"
                    }
                    Item { Layout.fillWidth: true }
                    M3Button {
                        text: "Сохранить"
                        variant: "tonal"
                        icon_: Icons.save
                        onClicked: backend.saveSettings()
                        ToolTip.visible: hovered; ToolTip.delay: 700
                        ToolTip.text: "Сохранить как настройки по умолчанию: запись в render-settings.ini (комментарии сохраняются)"
                    }
                }
            }
        }

        // right column
        ScrollView {
            id: rightScroll
            Layout.fillWidth: true
            Layout.fillHeight: true
            Layout.minimumWidth: 440
            contentWidth: availableWidth
            clip: true
            ColumnLayout {
                width: rightScroll.availableWidth
                spacing: 16
                ReplayCard { Layout.fillWidth: true; compact: win.compact }
                PreviewCard { Layout.fillWidth: true; compact: win.compact }
                RenderCard { Layout.fillWidth: true; onPickOutput: outDialog.open() }
            }
        }
    }

    // ------------------------------------------------------------------ drag & drop of .osr anywhere in the window
    DropArea {
        id: dropArea
        anchors.fill: parent
        onDropped: drop => {
            if (drop.hasUrls)
                backend.openReplay(drop.urls[0].toString())
        }
    }
    Rectangle {
        anchors.fill: parent
        visible: dropArea.containsDrag
        color: Qt.rgba(1, 0.4, 0.67, 0.18)
        border.color: Theme.primary
        border.width: 3
        Label { anchors.centerIn: parent; text: "Отпустите, чтобы открыть реплей"; font.pixelSize: 24; color: Theme.primary }
    }

    FileDialog {
        id: imageDialog
        title: "Картинка-оверлей"
        nameFilters: ["Изображения (*.png *.jpg *.jpeg *.webp)"]
        onAccepted: backend.setSetting("VerticalImage", selectedFile.toString().replace("file://", ""))
    }
    FileDialog {
        id: outDialog
        title: "Куда сохранить видео"
        fileMode: FileDialog.SaveFile
        nameFilters: ["MP4 (*.mp4)"]
        defaultSuffix: "mp4"
        onAccepted: backend.outputPath = selectedFile.toString().replace("file://", "")
    }

    // ------------------------------------------------------------------ snackbar
    Popup {
        id: snack
        parent: Overlay.overlay
        property string message
        property string kind: "info"
        property string actionLabel
        property string actionPath
        x: Math.round((parent.width - width) / 2)
        y: parent.height - height - 24
        width: Math.min(560, parent.width - 48)
        padding: 0
        modal: false
        focus: false
        closePolicy: Popup.NoAutoClose
        enter: Transition { NumberAnimation { property: "opacity"; from: 0; to: 1; duration: 150 } }
        exit: Transition { NumberAnimation { property: "opacity"; from: 1; to: 0; duration: 150 } }
        background: Rectangle {
            radius: 8
            color: snack.kind === "error" ? Theme.errorContainer : Theme.snack
            border.width: snack.kind === "error" ? 1 : 0
            border.color: Theme.error
        }
        contentItem: RowLayout {
            spacing: 8
            Label {
                Layout.fillWidth: true
                Layout.margins: 16
                text: snack.message
                wrapMode: Text.Wrap
                maximumLineCount: 3
                elide: Text.ElideRight
                font.pixelSize: 14
                color: snack.kind === "error" ? Theme.error : Theme.fgSnack
            }
            Button {
                visible: snack.actionLabel !== ""
                flat: true
                text: snack.actionLabel
                Material.foreground: Theme.dark ? "#B3205F" : Theme.primary
                onClicked: { backend.openFile(snack.actionPath); snack.close() }
            }
            ToolButton {
                contentItem: MIcon { text: Icons.close; size: 20; color: snack.kind === "error" ? Theme.error : Theme.fgSnack }
                onClicked: snack.close()
            }
        }
        Timer { id: snackTimer; interval: 8000; onTriggered: snack.close() }
    }
    Connections {
        target: backend
        function onToast(message, kind, actionLabel, actionPath) {
            snack.message = message
            snack.kind = kind
            snack.actionLabel = actionLabel
            snack.actionPath = actionPath
            snack.open()
            snackTimer.restart()
        }
    }
}
