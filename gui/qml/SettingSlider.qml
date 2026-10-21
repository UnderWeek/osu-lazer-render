import QtQuick
import QtQuick.Controls
import QtQuick.Controls.Material
import QtQuick.Layouts

Item {
    id: root
    property string key
    property string label
    property real from: 0
    property real to: 1
    property real stepSize: 0.01
    property int decimals: 2
    property bool percent: false
    Layout.fillWidth: true
    implicitHeight: 64

    ColumnLayout {
        anchors.fill: parent
        spacing: 0
        RowLayout {
            Layout.fillWidth: true
            Label { text: root.label; color: Theme.fgSurface; font.pixelSize: 14; Layout.fillWidth: true }
            Label {
                text: root.percent ? Math.round(sl.value * 100) + "%" : Number(sl.value).toFixed(root.decimals)
                color: Theme.primary
                font.pixelSize: 14
                font.weight: Font.Medium
            }
        }
        Slider {
            id: sl
            Layout.fillWidth: true
            from: root.from
            to: root.to
            stepSize: root.stepSize
            onMoved: backend.setSetting(root.key, value)
        }
    }
    Binding { target: sl; property: "value"; value: Number(backend.settings[root.key]); restoreMode: Binding.RestoreNone }

    HoverHandler { id: hh }
    ToolTip.visible: hh.hovered
    ToolTip.delay: 700
    ToolTip.text: root.key
}
