# DXR laboratory

Run from the parent directory with .NET 8 x64. The Vortice packages are pinned in packages.lock.json.
Use `dotnet restore RayBake --locked-mode`, then `dotnet build RayBake -c Release --no-restore -p:UseSharedCompilation=false`.
Running `dotnet RayBake/bin/Release/net8.0/RayBake.dll` without arguments checks the hardware and compiles the three DXR kernels.
Pass a local scene binary followed by one or more job JSON files to run a batch. Each job lives in a new output directory. See the parent directory for the Python exporter and tests.

Only trusted, locally generated binary inputs are supported. The format is private to this experiment. No engine module is loaded by the tracer.
