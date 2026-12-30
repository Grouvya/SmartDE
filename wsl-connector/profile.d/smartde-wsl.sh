# Only configure sessions that explicitly selected Smart DE.
if [ "${XDG_CURRENT_DESKTOP:-}" = "SmartDE" ]; then
    export _JAVA_AWT_WM_NONREPARENTING="1"
    export BROWSER="${BROWSER:-/usr/bin/smartde-wsl-open}"
fi
