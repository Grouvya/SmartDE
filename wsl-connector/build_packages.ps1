$buildId = [guid]::NewGuid().ToString("N")
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$ver = "19.9.249"
$assetsDir = Join-Path $root "Assets\WslConnector"
$distDir = Join-Path $root "dist"
New-Item -ItemType Directory -Force -Path $assetsDir | Out-Null
New-Item -ItemType Directory -Force -Path $distDir | Out-Null

function To-WslPath([string]$winPath) {
    $drive = $winPath.Substring(0, 1).ToLowerInvariant()
    $rest = $winPath.Substring(2).Replace('\', '/')
    return "/mnt/$drive$rest"
}

$wslRoot = To-WslPath $PSScriptRoot
$wslDist = To-WslPath $distDir

# 1. Build .deb package using Ubuntu WSL
$debScript = @"
set -e

mkdir -p /tmp/smartde-deb-$buildId/DEBIAN
mkdir -p /tmp/smartde-deb-$buildId/usr/bin
mkdir -p /tmp/smartde-deb-$buildId/etc/profile.d
mkdir -p /tmp/smartde-deb-$buildId/usr/share/xsessions
mkdir -p /tmp/smartde-deb-$buildId/usr/share/wayland-sessions
mkdir -p /tmp/smartde-deb-$buildId/usr/share/xdg-desktop-portal/portals
mkdir -p /tmp/smartde-deb-$buildId/usr/share/dbus-1/services

tr -d '\r' < '$wslRoot/bin/smartde-wsl-connector' > /tmp/smartde-deb-$buildId/usr/bin/smartde-wsl-connector
chmod 0755 /tmp/smartde-deb-$buildId/usr/bin/smartde-wsl-connector

cat << 'EOF' > /tmp/smartde-deb-$buildId/usr/bin/smartde-wsl-open
#!/bin/sh
exec /usr/bin/smartde-wsl-connector open "`$1"
EOF
chmod 0755 /tmp/smartde-deb-$buildId/usr/bin/smartde-wsl-open

tr -d '\r' < '$wslRoot/profile.d/smartde-wsl.sh' > /tmp/smartde-deb-$buildId/etc/profile.d/smartde-wsl.sh
chmod 0644 /tmp/smartde-deb-$buildId/etc/profile.d/smartde-wsl.sh

tr -d '\r' < '$wslRoot/xdg/smartde.desktop' > /tmp/smartde-deb-$buildId/usr/share/xsessions/smartde.desktop
cp /tmp/smartde-deb-$buildId/usr/share/xsessions/smartde.desktop /tmp/smartde-deb-$buildId/usr/share/wayland-sessions/smartde.desktop
chmod 0644 /tmp/smartde-deb-$buildId/usr/share/xsessions/smartde.desktop /tmp/smartde-deb-$buildId/usr/share/wayland-sessions/smartde.desktop

tr -d '\r' < '$wslRoot/xdg/smartde.portal' > /tmp/smartde-deb-$buildId/usr/share/xdg-desktop-portal/portals/smartde.portal
tr -d '\r' < '$wslRoot/xdg/org.freedesktop.impl.portal.desktop.smartde.service' > /tmp/smartde-deb-$buildId/usr/share/dbus-1/services/org.freedesktop.impl.portal.desktop.smartde.service
chmod 0644 /tmp/smartde-deb-$buildId/usr/share/xdg-desktop-portal/portals/smartde.portal /tmp/smartde-deb-$buildId/usr/share/dbus-1/services/org.freedesktop.impl.portal.desktop.smartde.service

cat << 'EOF' > /tmp/smartde-deb-$buildId/DEBIAN/control
Package: smartde-wsl-connector
Version: $ver
Section: x11
Priority: optional
Architecture: all
Depends: python3
Maintainer: Grouvya <dev@grouvya.site>
Description: Smart DE WSL Desktop Environment Connector
 Integrates WSL Linux GUI apps and desktop environment settings with Smart DE on Windows.
EOF

python3 -c "import ast,sys; ast.parse(open(sys.argv[1]).read())" /tmp/smartde-deb-$buildId/usr/bin/smartde-wsl-connector
dpkg-deb --root-owner-group --build /tmp/smartde-deb-$buildId '$wslDist/smartde-wsl-connector_${ver}_all.deb'
rm -rf /tmp/smartde-deb-$buildId
"@

$debSh = Join-Path $env:TEMP "build_smartde_deb.sh"
[System.IO.File]::WriteAllText($debSh, ($debScript -replace "`r`n", "`n"), [System.Text.UTF8Encoding]::new($false))
wsl.exe -d Ubuntu -- bash (To-WslPath $debSh)
if ($LASTEXITCODE -ne 0) { throw "Failed to build .deb package" }

# 2. Build .rpm package using fedoraremix WSL
$rpmScript = @"
set -e

mkdir -p /tmp/smartde-rpmbuild-$buildId/{BUILD,RPMS,SOURCES,SPECS,SRPMS}

tr -d '\r' < '$wslRoot/bin/smartde-wsl-connector' > /tmp/smartde-rpmbuild-$buildId/SOURCES/smartde-wsl-connector
tr -d '\r' < '$wslRoot/profile.d/smartde-wsl.sh' > /tmp/smartde-rpmbuild-$buildId/SOURCES/smartde-wsl.sh
tr -d '\r' < '$wslRoot/xdg/smartde.desktop' > /tmp/smartde-rpmbuild-$buildId/SOURCES/smartde.desktop
tr -d '\r' < '$wslRoot/xdg/smartde.portal' > /tmp/smartde-rpmbuild-$buildId/SOURCES/smartde.portal
tr -d '\r' < '$wslRoot/xdg/org.freedesktop.impl.portal.desktop.smartde.service' > /tmp/smartde-rpmbuild-$buildId/SOURCES/org.freedesktop.impl.portal.desktop.smartde.service

cat << 'EOF' > /tmp/smartde-rpmbuild-$buildId/SPECS/smartde-wsl-connector.spec
Name:           smartde-wsl-connector
Version:        $ver
Release:        1
Summary:        Smart DE WSL Desktop Environment Connector
License:        MIT
BuildArch:      noarch
Requires:       python3

%description
Integrates WSL Linux GUI apps and desktop environment settings with Smart DE on Windows.

%install
mkdir -p %{buildroot}/usr/bin
mkdir -p %{buildroot}/etc/profile.d
mkdir -p %{buildroot}/usr/share/xsessions
mkdir -p %{buildroot}/usr/share/wayland-sessions
mkdir -p %{buildroot}/usr/share/xdg-desktop-portal/portals
mkdir -p %{buildroot}/usr/share/dbus-1/services
install -m 0755 %{_sourcedir}/smartde-wsl-connector %{buildroot}/usr/bin/smartde-wsl-connector
printf '#!/bin/sh\nexec /usr/bin/smartde-wsl-connector open "`$1"\n' > %{buildroot}/usr/bin/smartde-wsl-open
chmod 0755 %{buildroot}/usr/bin/smartde-wsl-open
install -m 0644 %{_sourcedir}/smartde-wsl.sh %{buildroot}/etc/profile.d/smartde-wsl.sh
install -m 0644 %{_sourcedir}/smartde.desktop %{buildroot}/usr/share/xsessions/smartde.desktop
install -m 0644 %{_sourcedir}/smartde.desktop %{buildroot}/usr/share/wayland-sessions/smartde.desktop
install -m 0644 %{_sourcedir}/smartde.portal %{buildroot}/usr/share/xdg-desktop-portal/portals/smartde.portal
install -m 0644 %{_sourcedir}/org.freedesktop.impl.portal.desktop.smartde.service %{buildroot}/usr/share/dbus-1/services/org.freedesktop.impl.portal.desktop.smartde.service

%files
/usr/bin/smartde-wsl-connector
/usr/bin/smartde-wsl-open
/etc/profile.d/smartde-wsl.sh
/usr/share/xsessions/smartde.desktop
/usr/share/wayland-sessions/smartde.desktop
/usr/share/xdg-desktop-portal/portals/smartde.portal
/usr/share/dbus-1/services/org.freedesktop.impl.portal.desktop.smartde.service

EOF

rpmbuild --define "_topdir /tmp/smartde-rpmbuild-$buildId" -bb /tmp/smartde-rpmbuild-$buildId/SPECS/smartde-wsl-connector.spec
cp /tmp/smartde-rpmbuild-$buildId/RPMS/noarch/smartde-wsl-connector-${ver}-1.noarch.rpm '$wslDist/'
rm -rf /tmp/smartde-rpmbuild-$buildId
"@

$rpmSh = Join-Path $env:TEMP "build_smartde_rpm.sh"
[System.IO.File]::WriteAllText($rpmSh, ($rpmScript -replace "`r`n", "`n"), [System.Text.UTF8Encoding]::new($false))
wsl.exe -d fedoraremix -- bash (To-WslPath $rpmSh)
if ($LASTEXITCODE -ne 0) { throw "Failed to build .rpm package" }

Copy-Item -Force (Join-Path $distDir "smartde-wsl-connector_${ver}_all.deb") (Join-Path $assetsDir "smartde-wsl-connector.deb")
Copy-Item -Force (Join-Path $distDir "smartde-wsl-connector-${ver}-1.noarch.rpm") (Join-Path $assetsDir "smartde-wsl-connector.rpm")
Write-Host "Built and staged .deb and .rpm packages in $assetsDir"
