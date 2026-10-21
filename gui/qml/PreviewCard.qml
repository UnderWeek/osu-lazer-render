import QtQuick
import QtQuick.Controls
import QtQuick.Controls.Material
import QtQuick.Layouts
import QtMultimedia

Card {
    id: root
    title: "Предпросмотр"
    subtitle: "1/4 разрешения, текущие настройки"
    property bool compact: false
    readonly property bool vertical: backend.settings.Vertical === true
    property alias player: player

    function fmt(ms) {
        var s = Math.max(0, Math.floor(ms / 1000))
        return Math.floor(s / 60) + ":" + (s % 60 < 10 ? "0" : "") + (s % 60)
    }

    RowLayout {
        Layout.fillWidth: true
        spacing: 24

        // video area, 16:9 or 9:16 (vertical mode)
        Item {
            Layout.preferredWidth: root.compact ? 178 : 320
            Layout.preferredHeight: root.vertical ? (root.compact ? 150 : 200) : (root.compact ? 100 : 180)
            Layout.alignment: Qt.AlignTop
            Behavior on Layout.preferredHeight { NumberAnimation { duration: 200; easing.type: Easing.OutCubic } }

            Rectangle {
                id: frame
                anchors.centerIn: parent
                height: parent.height
                width: root.vertical ? Math.round(height * 9 / 16) : parent.width
                radius: 12
                color: "#000000"
                clip: true
                Behavior on width { NumberAnimation { duration: 200; easing.type: Easing.OutCubic } }

                VideoOutput { id: video; anchors.fill: parent; fillMode: VideoOutput.PreserveAspectFit }

                ColumnLayout {
                    anchors.centerIn: parent
                    spacing: 8
                    visible: backend.previewUrl.toString() === "" && !(backend.busy && backend.runKind === "preview")
                    MIcon { Layout.alignment: Qt.AlignHCenter; text: Icons.play_circle; size: 40; color: "#80FFFFFF" }
                    Label {
                        Layout.alignment: Qt.AlignHCenter
                        Layout.maximumWidth: frame.width - 24
                        horizontalAlignment: Text.AlignHCenter
                        wrapMode: Text.Wrap
                        text: backend.hasReplay ? "Нажмите «Предпросмотр»" : "Сначала откройте реплей"
                        color: "#B3FFFFFF"; font.pixelSize: 14
                    }
                }
                ColumnLayout {
                    anchors.centerIn: parent
                    spacing: 12
                    visible: backend.busy && backend.runKind === "preview"
                    BusyIndicator { Layout.alignment: Qt.AlignHCenter; running: parent.visible }
                    Label { Layout.alignment: Qt.AlignHCenter; text: "Рендерю предпросмотр…"; color: "#E6FFFFFF"; font.pixelSize: 14 }
                }
                MouseArea {
                    anchors.fill: parent
                    enabled: backend.previewUrl.toString() !== ""
                    onClicked: player.playbackState === MediaPlayer.PlayingState ? player.pause() : player.play()
                }
            }
        }

        ColumnLayout {
            Layout.fillWidth: true
            Layout.fillHeight: true
            spacing: 12

            RowLayout {
                Layout.fillWidth: true
                spacing: 12
                ColumnLayout {
                    Layout.fillWidth: true
                    spacing: 4
                    Label { text: "Начало, с"; color: Theme.fgSurfaceVariant; font.pixelSize: 12 }
                    TextField {
                        id: startField
                        Layout.fillWidth: true
                        text: "0"
                        Material.containerStyle: Material.Outlined
                        validator: DoubleValidator { bottom: 0; top: 36000; decimals: 1; notation: DoubleValidator.StandardNotation }
                        selectByMouse: true
                        ToolTip.visible: hovered; ToolTip.delay: 700; ToolTip.text: "--start"
                    }
                }
                ColumnLayout {
                    Layout.fillWidth: true
                    spacing: 4
                    Label { text: "Длина, с"; color: Theme.fgSurfaceVariant; font.pixelSize: 12 }
                    TextField {
                        id: lenField
                        Layout.fillWidth: true
                        text: "10"
                        Material.containerStyle: Material.Outlined
                        validator: DoubleValidator { bottom: 1; top: 600; decimals: 1; notation: DoubleValidator.StandardNotation }
                        selectByMouse: true
                        ToolTip.visible: hovered; ToolTip.delay: 700; ToolTip.text: "--duration-limit"
                    }
                }
            }
            M3Button {
                Layout.fillWidth: true
                text: "Предпросмотр"
                variant: "tonal"
                icon_: Icons.play_circle
                enabled: backend.hasReplay && !backend.busy
                onClicked: backend.startPreview(parseFloat(startField.text) || 0, Math.max(1, parseFloat(lenField.text) || 10))
            }
            Item { Layout.fillHeight: true }

            // transport
            RowLayout {
                Layout.fillWidth: true
                spacing: 8
                M3Button {
                    id: playBtn
                    variant: "tonal"
                    icon_: player.playbackState === MediaPlayer.PlayingState ? Icons.pause : Icons.play_arrow
                    iconSize: 24
                    implicitWidth: 40
                    enabled: backend.previewUrl.toString() !== ""
                    onClicked: player.playbackState === MediaPlayer.PlayingState ? player.pause() : player.play()
                }
                Slider {
                    id: seek
                    Layout.fillWidth: true
                    enabled: player.seekable
                    from: 0
                    to: Math.max(1, player.duration)
                    onMoved: player.position = value
                }
                Binding { target: seek; property: "value"; value: player.position; when: !seek.pressed; restoreMode: Binding.RestoreNone }
                Label {
                    text: root.fmt(player.position) + " / " + root.fmt(player.duration)
                    color: Theme.fgSurfaceVariant
                    font.pixelSize: 12
                }
            }
        }
    }

    MediaPlayer {
        id: player
        videoOutput: video
        audioOutput: AudioOutput { volume: 0.9 }
        source: backend.previewUrl
    }
    Connections {
        target: backend
        function onPreviewReady(url) { player.play() }
    }
}
