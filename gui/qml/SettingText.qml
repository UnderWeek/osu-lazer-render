import QtQuick
import QtQuick.Controls
import QtQuick.Controls.Material
import QtQuick.Layouts

// text field with optional browse / clear buttons (used for the overlay image path)
Item {
    id: root
    property string key
    property string label
    property string placeholder: ""
    property bool browsable: true   // folder button (file paths)
    property bool swatch: false     // colour preview for hex values
    signal browse
    Layout.fillWidth: true
    implicitHeight: 92

    ColumnLayout {
        anchors.fill: parent
        spacing: 4
        Label { text: root.label; color: Theme.fgSurface; font.pixelSize: 14 }
        RowLayout {
            Layout.fillWidth: true
            spacing: 8
            Rectangle {
                visible: root.swatch
                width: 32; height: 32; radius: 16
                color: /^#[0-9a-fA-F]{6}$/.test(tf.text) ? tf.text : "transparent"
                border.color: Theme.outline; border.width: 1
            }
            TextField {
                id: tf
                Layout.fillWidth: true
                selectByMouse: true
                placeholderText: root.placeholder
                Material.containerStyle: Material.Outlined
                onEditingFinished: backend.setSetting(root.key, text)
            }
            M3Button { visible: root.browsable; icon_: Icons.folder_open; variant: "tonal"; onClicked: root.browse() }
            M3Button { visible: root.browsable; icon_: Icons.close; variant: "icon"; enabled: tf.text !== ""; onClicked: backend.setSetting(root.key, "") }
        }
    }
    Binding { target: tf; property: "text"; value: String(backend.settings[root.key] ?? ""); when: !tf.activeFocus; restoreMode: Binding.RestoreNone }

    HoverHandler { id: hh }
    ToolTip.visible: hh.hovered
    ToolTip.delay: 700
    ToolTip.text: root.key
}
