import QtQuick
import QtQuick.Controls
import QtQuick.Controls.Material
import QtQuick.Layouts

Card {
    id: root
    signal pickOutput
    property bool logOpen: false
    readonly property bool rendering: backend.busy && backend.runKind === "render"

    // output path
    RowLayout {
        Layout.fillWidth: true
        spacing: 8
        TextField {
            id: outField
            Layout.fillWidth: true
            selectByMouse: true
            placeholderText: "Куда сохранить .mp4 (по умолчанию рядом с реплеем)"
            Material.containerStyle: Material.Outlined
            onEditingFinished: backend.outputPath = text
        }
        Binding { target: outField; property: "text"; value: backend.outputPath; when: !outField.activeFocus; restoreMode: Binding.RestoreNone }
        M3Button {
            text: "Папка"
            variant: "outlined"
            icon_: Icons.folder_open
            onClicked: root.pickOutput()
            ToolTip.visible: hovered; ToolTip.delay: 700; ToolTip.text: "Выбрать место сохранения"
        }
    }

    // primary action row
    RowLayout {
        Layout.fillWidth: true
        spacing: 12
        M3Button {
            id: renderBtn
            objectName: "renderButton"
            Layout.preferredWidth: 168
            implicitHeight: 52
            text: root.rendering ? "Рендерю…" : "Рендер"
            icon_: Icons.movie
            iconSize: 24
            font.pixelSize: 16
            enabled: backend.hasReplay && !backend.busy
            onClicked: backend.startRender(outField.text !== "" ? outField.text : backend.outputPath)
        }
        M3Button {
            text: "Отмена"
            variant: "tonal"
            icon_: Icons.stop_circle
            enabled: backend.busy
            onClicked: backend.cancel()
        }
        Item { Layout.fillWidth: true }
        ColumnLayout {
            spacing: 0
            Layout.alignment: Qt.AlignVCenter
            Label {
                Layout.alignment: Qt.AlignRight
                visible: backend.busy
                text: Math.round(backend.progress * 100) + "%"
                color: Theme.primary
                font.pixelSize: 20
                font.weight: Font.Medium
            }
            Label {
                Layout.alignment: Qt.AlignRight
                visible: backend.eta !== ""
                text: backend.eta
                color: Theme.fgSurfaceVariant
                font.pixelSize: 12
            }
        }
        M3Button {
            variant: "icon"
            ToolTip.visible: hovered; ToolTip.delay: 500; ToolTip.text: "Журнал"
            icon_: root.logOpen ? Icons.expand_less : Icons.expand_more
            onClicked: root.logOpen = !root.logOpen
        }
    }

    ColumnLayout {
        Layout.fillWidth: true
        spacing: 6
        ProgressBar {
            objectName: "renderProgress"
            Layout.fillWidth: true
            from: 0
            to: 1
            value: backend.progress
            Material.accent: Theme.primary
        }
        Label {
            Layout.fillWidth: true
            text: backend.status === "" ? "Готов к рендеру" : backend.status
            color: Theme.fgSurfaceVariant
            font.pixelSize: 13
            wrapMode: Text.WordWrap
        }
    }

    // collapsible log
    Rectangle {
        Layout.fillWidth: true
        Layout.preferredHeight: root.logOpen ? 160 : 0
        visible: Layout.preferredHeight > 1
        radius: 8
        color: Theme.dark ? "#120E10" : "#F1E3E8"
        clip: true
        Behavior on Layout.preferredHeight { NumberAnimation { duration: 180; easing.type: Easing.OutCubic } }
        ScrollView {
            anchors.fill: parent
            anchors.margins: 8
            TextArea {
                readOnly: true
                text: backend.log
                wrapMode: TextArea.Wrap
                font.family: "Menlo"
                font.pixelSize: 11
                color: Theme.fgSurfaceVariant
                background: null
                onTextChanged: cursorPosition = length
            }
        }
    }
}
