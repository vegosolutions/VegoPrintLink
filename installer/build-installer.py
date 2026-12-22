"""Build Vego PrintLink's self-contained Windows x64 installer."""
from pathlib import Path
import os
import subprocess
import tempfile
import zipfile

root = Path(__file__).resolve().parent.parent
artifacts = root / "artifacts"
artifacts.mkdir(exist_ok=True)
output = artifacts / "Vego-PrintLink-v1.2"
output.mkdir(exist_ok=True)
env = os.environ.copy()
env.update(APPDATA=str(root/".dotnet-home/appdata"), LOCALAPPDATA=str(root/".dotnet-home/local"),
           DOTNET_CLI_HOME=str(root/".dotnet-home"),
           NUGET_PACKAGES=os.environ.get("NUGET_PACKAGES", str(Path.home()/".nuget/packages")),
           DOTNET_CLI_TELEMETRY_OPTOUT="1", DOTNET_SKIP_FIRST_TIME_EXPERIENCE="1")
csc = Path(os.environ["WINDIR"]) / "Microsoft.NET/Framework64/v4.0.30319/csc.exe"
source = root / "installer/Setup.cs"
icon = root / "src/Vego.Print.Desktop/Assets/PrintLink.ico"
refs = ["System.dll", "System.Core.dll", "System.Drawing.dll", "System.Windows.Forms.dll",
        "System.IO.Compression.dll", "Microsoft.CSharp.dll"]

def compile_setup(target, extra):
    subprocess.run([str(csc), "/nologo", "/target:winexe", "/optimize+", "/codepage:65001",
                    "/win32icon:"+str(icon), "/out:"+str(target),
                    *["/reference:"+r for r in refs], *extra, str(source)], check=True)

with tempfile.TemporaryDirectory(prefix="printlink-build-", dir=artifacts) as temp:
    work = Path(temp)
    app = work / "app"
    subprocess.run(["dotnet", "publish", str(root/"src/Vego.Print.Desktop/Vego.Print.Desktop.csproj"),
                    "-c", "Release", "-r", "win-x64", "--self-contained", "true", "--no-restore",
                    "--nologo", "-m:1", "-nr:false", "-o", str(app)], env=env, check=True)
    compile_setup(app/"uninstall.exe", ["/define:UNINSTALLER"])
    payload = work/"payload.zip"
    with zipfile.ZipFile(payload, "w", zipfile.ZIP_DEFLATED, compresslevel=6) as z:
        for file in sorted(app.rglob("*")):
            if file.is_file() and file.suffix.lower() != ".pdb":
                z.write(file, file.relative_to(app).as_posix())
    with zipfile.ZipFile(payload) as z:
        assert z.testzip() is None
        for name in ("VegoPrintLink.exe", "VegoPrintLink.dll", "coreclr.dll", "PresentationFramework.dll", "uninstall.exe"):
            assert name in z.namelist(), name
    compile_setup(output/"install.exe", ["/resource:"+str(payload)+",Vego.Payload.zip"])
    with zipfile.ZipFile(output/"Vego-PrintLink-portatil.zip", "w", zipfile.ZIP_DEFLATED) as z:
        for file in sorted(app.rglob("*")):
            if file.is_file() and file.suffix.lower() != ".pdb" and file.name != "uninstall.exe":
                z.write(file, file.relative_to(app).as_posix())
print("Pacote:", output)
