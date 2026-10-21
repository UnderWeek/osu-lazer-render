import QtQuick
import QtQuick.Controls
import QtQuick.Controls.Material
import QtQuick.Layouts

Item {
    id: root
    property string key
    property string label
    property string description: ""
    Layout.fillWidth: true
    implicitHeight: Math.max(48, row.implicitHeight + 12)

    RowLayout {
        id: row
        anchors { left: parent.left; right: parent.right; verticalCenter: parent.verticalCenter }
        spacing: 16
        ColumnLayout {
            spacing: 0
            Layout.fillWidth: true
            Label { text: root.label; color: Theme.fgSurface; font.pixelSize: 14; Layout.fillWidth: true; wrapMode: Text.WordWrap }
            Label { visible: root.description !== ""; text: root.description; color: Theme.fgSurfaceVariant; font.pixelSize: 12; Layout.fillWidth: true; wrapMode: Text.WordWrap }
        }
        Switch {
            id: sw
            onToggled: backend.setSetting(root.key, checked)
        }
    }
    Binding { target: sw; property: "checked"; value: backend.settings[root.key] === true; restoreMode: Binding.RestoreNone }

    HoverHandler { id: hh }
    ToolTip.visible: hh.hovered
    ToolTip.delay: 700
    ToolTip.text: root.key
}
