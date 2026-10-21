import QtQuick
import QtQuick.Controls

Label {
    property int size: 24
    font.family: Icons.family
    font.pixelSize: size
    horizontalAlignment: Text.AlignHCenter
    verticalAlignment: Text.AlignVCenter
    color: Theme.fgSurface
}
