import QtQuick
import QtQuick.Controls
import QtQuick.Controls.Material
import QtQuick.Layouts

Item {
    id: root
    property string key
    property string label
    // list of { text, value }
    property var options: []
    property bool busy: false
    Layout.fillWidth: true
    implicitHeight: 84

    ColumnLayout {
        anchors.fill: parent
        spacing: 4
        Label { text: root.label; color: Theme.fgSurface; font.pixelSize: 14 }
        RowLayout {
            Layout.fillWidth: true
            spacing: 8
            ComboBox {
                id: cb
                Layout.fillWidth: true
                Material.containerStyle: Material.Outlined
                model: root.options
                textRole: "text"
                valueRole: "value"
                onActivated: backend.setSetting(root.key, currentValue)
            }
            BusyIndicator { visible: root.busy; running: root.busy; Layout.preferredWidth: 32; Layout.preferredHeight: 32 }
        }
    }
    function indexOfValue() {
        var cur = backend.settings[root.key]
        for (var i = 0; i < root.options.length; ++i)
            if (String(root.options[i].value) === String(cur))
                return i
        return -1
    }
    Binding { target: cb; property: "currentIndex"; value: root.indexOfValue(); restoreMode: Binding.RestoreNone }
    onOptionsChanged: cb.currentIndex = indexOfValue()

    HoverHandler { id: hh }
    ToolTip.visible: hh.hovered
    ToolTip.delay: 700
    ToolTip.text: root.key
}
