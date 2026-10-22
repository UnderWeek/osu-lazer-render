pragma Singleton
import QtQuick

// Material Symbols Rounded (Apache 2.0), subset bundled in gui/fonts. Icons are addressed by code point.
QtObject {
    readonly property FontLoader loader: FontLoader { source: Qt.resolvedUrl("../fonts/MaterialSymbolsRounded-subset.ttf") }
    readonly property string family: loader.name

    readonly property string movie: "\ue404"
    readonly property string wallpaper: "\ue1bc"
    readonly property string palette: "\ue40a"
    readonly property string dashboard: "\ue871"
    readonly property string music_note: "\ue405"
    readonly property string smartphone: "\ue7ba"
    readonly property string play_arrow: "\ue037"
    readonly property string pause: "\ue034"
    readonly property string upload_file: "\ue9fc"
    readonly property string folder_open: "\ue2c8"
    readonly property string dark_mode: "\ue51c"
    readonly property string light_mode: "\ue518"
    readonly property string close: "\ue5cd"
    readonly property string play_circle: "\ue1c4"
    readonly property string expand_more: "\ue5cf"
    readonly property string expand_less: "\ue5ce"
    readonly property string restart_alt: "\uf053"
    readonly property string save: "\ue161"
    readonly property string mouse: "\ue323"
    readonly property string stop_circle: "\uef71"
}
