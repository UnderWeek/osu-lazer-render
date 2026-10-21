import QtQuick
import QtQuick.Controls
import QtQuick.Controls.Material
import QtQuick.Layouts
import QtQuick.Dialogs

Rectangle {
    id: root
    property bool compact: false
    readonly property var info: backend.replayInfo
    readonly property bool loaded: backend.hasReplay

    radius: Theme.radiusCard
    color: Theme.card
    border.color: Theme.outline
    border.width: 1
    clip: true
    implicitHeight: loaded ? loadedCol.implicitHeight : emptyCol.implicitHeight + 48
    Behavior on implicitHeight { NumberAnimation { duration: 200; easing.type: Easing.OutCubic } }

    FileDialog {
        id: openDialog
        title: "Открыть реплей"
        nameFilters: ["Реплеи osu! (*.osr)"]
        onAccepted: backend.openReplay(selectedFile.toString())
    }

    // ------------------------------------------------------------------ empty / loading: big drop zone
    ColumnLayout {
        id: emptyCol
        visible: !root.loaded
        anchors { left: parent.left; right: parent.right; top: parent.top; margins: 24 }
        spacing: 16

        Rectangle {
            Layout.fillWidth: true
            Layout.preferredHeight: root.compact ? 128 : 152
            radius: 12
            color: dz.containsMouse ? Qt.alpha(Theme.primary, 0.08) : "transparent"
            border.width: 2
            border.color: backend.replayError !== "" ? Theme.error : Theme.outline
            Behavior on color { ColorAnimation { duration: 150 } }
            ColumnLayout {
                anchors.centerIn: parent
                width: parent.width - 32
                spacing: 8
                MIcon { Layout.alignment: Qt.AlignHCenter; text: Icons.upload_file; size: 36; color: Theme.primary; visible: !backend.replayLoading }
                Label {
                    Layout.alignment: Qt.AlignHCenter
                    text: backend.replayLoading ? "Читаю реплей…" : "Перетащите .osr сюда"
                    font.pixelSize: 20
                    color: Theme.fgSurface
                }
                Label {
                    Layout.alignment: Qt.AlignHCenter
                    Layout.fillWidth: true
                    visible: !backend.replayLoading
                    text: backend.replayError !== "" ? backend.replayError : "или выберите файл реплея вручную"
                    color: backend.replayError !== "" ? Theme.error : Theme.fgSurfaceVariant
                    font.pixelSize: 13
                    wrapMode: Text.WordWrap
                    horizontalAlignment: Text.AlignHCenter
                }
                M3Button {
                    Layout.alignment: Qt.AlignHCenter
                    visible: !backend.replayLoading
                    text: "Выбрать файл"
                    icon_: Icons.upload_file
                    onClicked: openDialog.open()
                }
                BusyIndicator { Layout.alignment: Qt.AlignHCenter; visible: backend.replayLoading; running: visible }
            }
            MouseArea { id: dz; anchors.fill: parent; hoverEnabled: true; z: -1; onClicked: if (!backend.replayLoading) openDialog.open() }
        }
    }

    // ------------------------------------------------------------------ loaded: compact banner + one info row
    ColumnLayout {
        id: loadedCol
        visible: root.loaded
        anchors { left: parent.left; right: parent.right; top: parent.top }
        spacing: 0

        Item {
            Layout.fillWidth: true
            Layout.preferredHeight: root.compact ? 60 : 92
            Rectangle { anchors.fill: parent; color: Theme.cardHigh }
            Image {
                anchors.fill: parent
                source: root.info.backgroundUrl ?? ""
                fillMode: Image.PreserveAspectCrop
                asynchronous: true
                opacity: status === Image.Ready ? 1 : 0
                Behavior on opacity { NumberAnimation { duration: 300 } }
            }
            Rectangle {
                anchors.fill: parent
                gradient: Gradient {
                    GradientStop { position: 0.0; color: "#20000000" }
                    GradientStop { position: 1.0; color: "#E6000000" }
                }
            }
            ColumnLayout {
                anchors { left: parent.left; right: changeBtn.left; bottom: parent.bottom; margins: 12; rightMargin: 8 }
                spacing: 0
                Label {
                    Layout.fillWidth: true
                    text: root.info.title ?? ""
                    font.pixelSize: 20
                    font.weight: Font.Medium
                    color: "#FFFFFF"
                    elide: Text.ElideRight
                }
                Label {
                    Layout.fillWidth: true
                    text: (root.info.artist ?? "") + "  ·  [" + (root.info.version ?? "") + "]  ·  mapped by " + (root.info.mapper ?? "")
                    font.pixelSize: 12
                    color: "#E6FFFFFF"
                    elide: Text.ElideRight
                }
            }
            M3Button {
                id: changeBtn
                anchors { right: parent.right; verticalCenter: parent.verticalCenter; rightMargin: 12 }
                text: "Другой реплей"
                variant: "tonal"
                icon_: Icons.upload_file
                onClicked: openDialog.open()
            }
        }

        RowLayout {
            Layout.fillWidth: true
            Layout.margins: 12
            spacing: 16

            Flow {
                Layout.fillWidth: true
                Layout.alignment: Qt.AlignVCenter
                spacing: 8
                Chip { text: info.player ?? ""; tonal: true }
                Chip { text: info.ruleset === "osu" ? "osu!" : (info.ruleset ?? "") }
                Repeater {
                    model: (info.mods && info.mods.length > 0) ? info.mods : ["NoMod"]
                    Chip { required property string modelData; text: modelData; tonal: modelData !== "NoMod" }
                }
            }
            Repeater {
                model: [
                    { k: "Ранг", v: info.rank ?? "", big: true },
                    { k: "Счёт", v: info.scoreText ?? "" },
                    { k: "Точность", v: info.accuracyText ?? "" },
                    { k: "Комбо", v: (info.max_combo ?? 0) + "x" },
                    { k: "Длина", v: info.lengthText ?? "" }
                ]
                ColumnLayout {
                    required property var modelData
                    Layout.alignment: Qt.AlignVCenter
                    spacing: 0
                    Label { text: modelData.k; font.pixelSize: 11; color: Theme.fgSurfaceVariant }
                    Label {
                        text: modelData.v
                        font.pixelSize: modelData.big === true ? 22 : 16
                        font.weight: Font.Medium
                        color: modelData.big === true ? Theme.primary : Theme.fgSurface
                    }
                }
            }
        }
    }
}
