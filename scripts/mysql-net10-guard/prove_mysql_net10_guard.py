#!/usr/bin/env python3
"""Prove that the Elsa MySQL EF Core packages refuse a net10.0 consumer with a clear build error.

Pomelo.EntityFrameworkCore.MySql has no EF Core 10 build yet, so the MySQL providers ship lib/net9.0 only and carry
build/MySqlNet10Guard.targets as buildTransitive/net10.0/<PackageId>.targets. This script checks both halves:

1. Every MySQL provider package has lib/net9.0, no other lib folder, and the guard at buildTransitive/net10.0.
2. A fresh PackageReference consumer of Elsa.Persistence.EFCore.MySql builds on net9.0. On net10.0, restore first
   reports NU1107 (Pomelo 9 caps EF Core Relational below 10 while the rest of Elsa needs EF Core 10). Once the
   consumer resolves that conflict the way NuGet suggests, by referencing EF Core Relational 10 directly, restore
   succeeds and the build fails with exactly GUARD_MESSAGE instead of failing later at runtime.

Packages are packed into a temporary local feed with a throwaway version; nothing is published. Run from the
repository root:

    python3 scripts/mysql-net10-guard/prove_mysql_net10_guard.py

Delete this script together with the guard once Pomelo ships EF Core 10 support.
"""

from __future__ import annotations

import re
import shutil
import subprocess
import sys
import tempfile
import time
import zipfile
from pathlib import Path

GUARD_MESSAGE = "Elsa MySQL providers require net9 until Pomelo ships EF Core 10 support."
ROOT = Path(__file__).resolve().parents[2]
CONSUMED = ROOT / "core/src/modules/Elsa.Persistence.EFCore.MySql/Elsa.Persistence.EFCore.MySql.csproj"
MYSQL_PROVIDERS = [
    CONSUMED,
    ROOT / "core/src/modules/Elsa.AI.Persistence.EFCore.MySql/Elsa.AI.Persistence.EFCore.MySql.csproj",
    ROOT / "core/src/modules/Elsa.ExternalAuthentication.Persistence.EFCore.MySql/Elsa.ExternalAuthentication.Persistence.EFCore.MySql.csproj",
    ROOT / "core/src/modules/Elsa.Secrets.Persistence.EFCore.MySql/Elsa.Secrets.Persistence.EFCore.MySql.csproj",
    ROOT / "core/src/modules/Elsa.UserTasks.Persistence.EFCore.MySql/Elsa.UserTasks.Persistence.EFCore.MySql.csproj",
    ROOT / "extensions/src/agents/Elsa.Agents.Persistence.EFCore.MySql/Elsa.Agents.Persistence.EFCore.MySql.csproj",
    ROOT / "extensions/src/scheduling/Elsa.Scheduling.Quartz.EFCore.MySql/Elsa.Scheduling.Quartz.EFCore.MySql.csproj",
]


def run(command: list[str], cwd: Path = ROOT, check: bool = True) -> subprocess.CompletedProcess[str]:
    print("+", " ".join(command), flush=True)
    result = subprocess.run(command, cwd=cwd, text=True, stdout=subprocess.PIPE, stderr=subprocess.STDOUT)
    if check and result.returncode != 0:
        print(result.stdout)
        raise SystemExit(f"Command failed with exit code {result.returncode}")
    return result


def project_closure(project: Path) -> list[Path]:
    """The project plus every project it references, so the consumer can restore from the local feed alone."""
    seen: dict[Path, None] = {}
    pending = [project.resolve()]
    while pending:
        current = pending.pop()
        if current in seen:
            continue
        seen[current] = None
        for include in re.findall(r'<ProjectReference Include="([^"]+)"', current.read_text(encoding="utf-8")):
            pending.append((current.parent / include.replace("\\", "/")).resolve())
    return list(seen)


def pack(project: Path, feed: Path, version: str) -> None:
    run(["dotnet", "pack", str(project), "-c", "Release", "-m:2", "-nologo", "-v:q", "-o", str(feed),
         f"-p:PackageVersion={version}", "-p:IsPackable=true", "-p:IncludeSymbols=false"])


def check_layout(feed: Path, project: Path, version: str) -> None:
    package_id = project.stem
    with zipfile.ZipFile(feed / f"{package_id}.{version}.nupkg") as package:
        names = package.namelist()
    lib_folders = sorted({name.split("/")[1] for name in names if name.startswith("lib/")})
    guard = f"buildTransitive/net10.0/{package_id}.targets"
    if lib_folders != ["net9.0"]:
        raise SystemExit(f"{package_id}: expected lib/net9.0 only, found {lib_folders}")
    if guard not in names:
        raise SystemExit(f"{package_id}: missing {guard}")
    print(f"{package_id}: lib/net9.0 + {guard}")


def write_consumer(directory: Path, feed: Path, version: str, ef10_relational: str | None) -> None:
    directory.mkdir()
    (directory / "NuGet.Config").write_text(f"""<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <packageSources>
    <clear />
    <add key="local" value="{feed}" />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
</configuration>
""", encoding="utf-8")
    # Isolate the consumer from the repository's Directory.*.props/targets and central package management.
    for name in ("Directory.Build.props", "Directory.Build.targets", "Directory.Packages.props"):
        (directory / name).write_text("<Project />\n", encoding="utf-8")
    direct = "" if ef10_relational is None else f"""
  <ItemGroup Condition="'$(TargetFramework)' == 'net10.0'">
    <PackageReference Include="Microsoft.EntityFrameworkCore.Relational" Version="{ef10_relational}" />
  </ItemGroup>"""
    (directory / "Consumer.csproj").write_text(f"""<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <NoWarn>$(NoWarn);NU1608;NU1901;NU1902;NU1903;NU1904</NoWarn>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="{CONSUMED.stem}" Version="{version}" />
  </ItemGroup>{direct}
</Project>
""", encoding="utf-8")
    (directory / "Class1.cs").write_text("namespace Consumer; public static class Class1 { }\n", encoding="utf-8")


def ef10_relational_version() -> str:
    """The EF Core Relational version the net10.0 Elsa packages depend on."""
    text = (ROOT / "Directory.Packages.props").read_text(encoding="utf-8")
    net10 = text[text.index("<ItemGroup Condition=\"'$(TargetFramework)' == 'net10.0'\">"):]
    return re.search(r'Include="Microsoft.EntityFrameworkCore.Relational" Version="([^"]+)"', net10).group(1)


def main() -> int:
    version = f"0.0.0-mysqlguard.{int(time.time())}"
    work = Path(tempfile.mkdtemp(prefix="mysql-net10-guard-"))
    feed = work / "feed"
    try:
        for project in dict.fromkeys(project_closure(CONSUMED) + [p.resolve() for p in MYSQL_PROVIDERS]):
            pack(project, feed, version)
        for project in MYSQL_PROVIDERS:
            check_layout(feed, project, version)

        net9 = work / "net9"
        write_consumer(net9, feed, version, None)
        (net9 / "Consumer.csproj").write_text((net9 / "Consumer.csproj").read_text().replace(
            "<TargetFramework>net10.0</TargetFramework>", "<TargetFramework>net9.0</TargetFramework>"))
        result = run(["dotnet", "build", "-nologo"], cwd=net9, check=False)
        if result.returncode != 0:
            print(result.stdout)
            raise SystemExit("net9.0 consumer should build")
        print("net9.0 consumer: build succeeded")

        plain = work / "net10-plain"
        write_consumer(plain, feed, version, None)
        result = run(["dotnet", "restore", "-nologo"], cwd=plain, check=False)
        if result.returncode == 0 or "NU1107" not in result.stdout:
            print(result.stdout)
            raise SystemExit("plain net10.0 consumer should fail restore with NU1107")
        print("net10.0 consumer: restore failed with NU1107 (EF Core Relational 9 vs 10)")

        resolved = work / "net10-resolved"
        write_consumer(resolved, feed, version, ef10_relational_version())
        result = run(["dotnet", "build", "-nologo"], cwd=resolved, check=False)
        if result.returncode == 0 or f"error : {GUARD_MESSAGE}" not in result.stdout:
            print(result.stdout)
            raise SystemExit("net10.0 consumer with EF Core 10 should fail with the MySQL guard error")
        print(f"net10.0 consumer with EF Core Relational 10: build failed with \"{GUARD_MESSAGE}\"")
    finally:
        shutil.rmtree(work, ignore_errors=True)
        # The throwaway packages were extracted into the global packages folder; drop them again.
        cache = Path.home() / ".nuget/packages"
        for extracted in cache.glob(f"*/{version}"):
            shutil.rmtree(extracted, ignore_errors=True)
    return 0


if __name__ == "__main__":
    sys.exit(main())
