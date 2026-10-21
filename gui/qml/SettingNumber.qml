import QtQuick
import QtQuick.Controls
import QtQuick.Controls.Material
import QtQuick.Layouts

Item {
    id: root
    property string key
    property string label
    property bool isInt: true
    property real from: 0
    property real to: 100000
    property string suffix: ""
    property string description: ""
    Layout.fillWidth: true
    implicitHeight: Math.max(64, row.implicitHeight + 8)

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
        TextField {
            id: tf
            Layout.preferredWidth: 112
            Layout.alignment: Qt.AlignVCenter
            topPadding: 14
            bottomPadding: 14
            horizontalAlignment: Text.AlignRight
            selectByMouse: true
            Material.containerStyle: Material.Outlined
            inputMethodHints: Qt.ImhFormattedNumbersOnly
            validator: root.isInt ? intV : dblV
            onEditingFinished: {
                var v = parseFloat(text.replace(",", "."))
                if (!isNaN(v))
                    backend.setSetting(root.key, Math.min(root.to, Math.max(root.from, v)))
                text = Qt.binding(function () { return root.shown() })
            }
        }
        Label { text: root.suffix; color: Theme.fgSurfaceVariant; font.pixelSize: 12; Layout.preferredWidth: 20 }
    }
    IntValidator { id: intV; bottom: root.from; top: root.to }
    DoubleValidator { id: dblV; bottom: root.from; top: root.to; decimals: 3; notation: DoubleValidator.StandardNotation }

    function shown() {
        var v = backend.settings[root.key]
        return v === undefined ? "" : String(v)
    }
    Binding { target: tf; property: "text"; value: root.shown(); when: !tf.activeFocus; restoreMode: Binding.RestoreNone }

    HoverHandler { id: hh }
    ToolTip.visible: hh.hovered
    ToolTip.delay: 700
    ToolTip.text: root.key
}
