import pathlib
import subprocess
import sys

root = pathlib.Path(__file__).resolve().parents[1]
project = root / "test" / "Probe.csproj"
subprocess.run(["dotnet", "build", project, "--nologo"], check=True)
server = subprocess.Popen([sys.executable, root / "server.py", "--port", "0"],
                          stdout=subprocess.PIPE, text=True)
try:
    port = int(server.stdout.readline().split()[-1].rstrip(")"))
    subprocess.run(["dotnet", "run", "--project", project, "--no-build", "--", str(port)],
                   check=True, timeout=20)
finally:
    server.terminate()
    print(server.communicate()[0])
