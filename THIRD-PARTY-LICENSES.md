# Third-Party Licenses

Sovereign Workshop is released under the [MIT License](LICENSE). It incorporates the third-party dependencies inventoried below.

- **.NET**: 233 unique packages (44 direct, 189 transitive), generated from `dotnet list package --include-transitive` across all projects in `SovereignWorkshop.sln`.
- **npm**: 256 production packages (no devDependencies), resolved from `SovereignWorkshop.Client/package-lock.json`.

License metadata for NuGet packages was read from each package's manifest on nuget.org; full license texts are available at the listed sources or bundled inside the packages.

*Inventory generated 2026-12-12.*

## Notable licenses

| Package | License | Note |
|---|---|---|
| `jschardet` | LGPL-2.1+ | Copyleft; used unmodified as a transitive dependency. Full text: https://www.gnu.org/licenses/lgpl-2.1.html |
| `dompurify` | MPL-2.0 OR Apache-2.0 | Dual-licensed; Apache-2.0 elected. |
| `LibGit2Sharp.NativeBinaries` | MIT (bundled libgit2 license) | License file included in the package. |

## .NET dependencies

| Package | Version | License | Type | Source |
|---|---|---|---|---|
| `Castle.Core` | 5.1.1 | Apache-2.0 | transitive | [link](http://www.castleproject.org/) |
| `DotNetEnv` | 3.1.1 | see `LICENSE` in package | direct | [link](https://github.com/tonerdo/dotnet-env) |
| `HtmlAgilityPack` | 1.12.4 | MIT | direct | [link](http://html-agility-pack.net/) |
| `Humanizer.Core` | 2.14.1 | MIT | transitive | [link](https://github.com/Humanizr/Humanizer) |
| `LibGit2Sharp.NativeBinaries` | 2.0.323 | see `libgit2/libgit2.license.txt` in package | direct | [link](https://github.com/libgit2/libgit2sharp.nativebinaries) |
| `LibGit2Sharp` | 0.31.0 | see `App_Readme/LICENSE.md` in package | direct | [link](https://github.com/libgit2/libgit2sharp/) |
| `Markdig` | 0.43.0 | BSD-2-Clause | direct | [link](https://github.com/xoofx/markdig) |
| `Microsoft.AspNetCore.Connections.Abstractions` | 8.0.0 | MIT | transitive | [link](https://asp.net/) |
| `Microsoft.AspNetCore.Http.Abstractions` | 2.3.0 | https://raw.githubusercontent.com/aspnet/AspNetCore/2.0.0/LICENSE.txt | transitive | [link](https://asp.net/) |
| `Microsoft.AspNetCore.Http.Features` | 2.3.0 | https://raw.githubusercontent.com/aspnet/AspNetCore/2.0.0/LICENSE.txt | transitive | [link](https://asp.net/) |
| `Microsoft.AspNetCore.Http` | 2.3.0 | https://raw.githubusercontent.com/aspnet/AspNetCore/2.0.0/LICENSE.txt | direct | [link](https://asp.net/) |
| `Microsoft.AspNetCore.OpenApi` | 8.0.22 | MIT | direct | [link](https://asp.net/) |
| `Microsoft.AspNetCore.SignalR.Common` | 8.0.0 | MIT | direct | [link](https://asp.net/) |
| `Microsoft.AspNetCore.SignalR.Protocols.Json` | 8.0.0 | MIT | direct | [link](https://asp.net/) |
| `Microsoft.AspNetCore.WebUtilities` | 2.3.0 | https://raw.githubusercontent.com/aspnet/AspNetCore/2.0.0/LICENSE.txt | transitive | [link](https://asp.net/) |
| `Microsoft.Bcl.AsyncInterfaces` | 6.0.0 | MIT | transitive | [link](https://dot.net/) |
| `Microsoft.Bcl.AsyncInterfaces` | 7.0.0 | MIT | transitive | [link](https://dot.net/) |
| `Microsoft.Build.Framework` | 16.10.0 | MIT | transitive | [link](http://go.microsoft.com/fwlink/?LinkId=624683) |
| `Microsoft.CodeAnalysis.Analyzers` | 3.3.3 | MIT | transitive | [link](https://github.com/dotnet/roslyn-analyzers) |
| `Microsoft.CodeAnalysis.Analyzers` | 3.3.4 | MIT | transitive | [link](https://github.com/dotnet/roslyn-analyzers) |
| `Microsoft.CodeAnalysis.Common` | 4.5.0 | MIT | transitive | [link](https://github.com/dotnet/roslyn) |
| `Microsoft.CodeAnalysis.Common` | 4.8.0 | MIT | direct | [link](https://github.com/dotnet/roslyn) |
| `Microsoft.CodeAnalysis.CSharp.Workspaces` | 4.5.0 | MIT | transitive | [link](https://github.com/dotnet/roslyn) |
| `Microsoft.CodeAnalysis.CSharp.Workspaces` | 4.8.0 | MIT | direct | [link](https://github.com/dotnet/roslyn) |
| `Microsoft.CodeAnalysis.CSharp` | 4.5.0 | MIT | transitive | [link](https://github.com/dotnet/roslyn) |
| `Microsoft.CodeAnalysis.CSharp` | 4.8.0 | MIT | direct | [link](https://github.com/dotnet/roslyn) |
| `Microsoft.CodeAnalysis.Workspaces.Common` | 4.5.0 | MIT | transitive | [link](https://github.com/dotnet/roslyn) |
| `Microsoft.CodeAnalysis.Workspaces.Common` | 4.8.0 | MIT | direct | [link](https://github.com/dotnet/roslyn) |
| `Microsoft.CodeAnalysis.Workspaces.MSBuild` | 4.8.0 | MIT | direct | [link](https://github.com/dotnet/roslyn) |
| `Microsoft.CodeCoverage` | 18.0.1 | MIT | transitive | [link](https://github.com/microsoft/vstest) |
| `Microsoft.Data.Sqlite.Core` | 8.0.14 | MIT | transitive | [link](https://docs.microsoft.com/dotnet/standard/data/sqlite/) |
| `Microsoft.EntityFrameworkCore.Abstractions` | 8.0.14 | MIT | transitive | [link](https://docs.microsoft.com/ef/core/) |
| `Microsoft.EntityFrameworkCore.Analyzers` | 8.0.14 | MIT | transitive | [link](https://docs.microsoft.com/ef/core/) |
| `Microsoft.EntityFrameworkCore.Design` | 8.0.14 | MIT | direct | [link](https://docs.microsoft.com/ef/core/) |
| `Microsoft.EntityFrameworkCore.Relational` | 8.0.14 | MIT | transitive | [link](https://docs.microsoft.com/ef/core/) |
| `Microsoft.EntityFrameworkCore.Sqlite.Core` | 8.0.14 | MIT | transitive | [link](https://docs.microsoft.com/ef/core/) |
| `Microsoft.EntityFrameworkCore.Sqlite` | 8.0.14 | MIT | direct | [link](https://docs.microsoft.com/ef/core/) |
| `Microsoft.EntityFrameworkCore.Tools` | 8.0.14 | MIT | direct | [link](https://docs.microsoft.com/ef/core/) |
| `Microsoft.EntityFrameworkCore` | 8.0.14 | MIT | direct | [link](https://docs.microsoft.com/ef/core/) |
| `Microsoft.Extensions.AI.Abstractions` | 10.0.0 | MIT | transitive | [link](https://dot.net/) |
| `Microsoft.Extensions.ApiDescription.Server` | 6.0.5 | MIT | transitive | [link](https://asp.net/) |
| `Microsoft.Extensions.Caching.Abstractions` | 8.0.0 | MIT | transitive | [link](https://dot.net/) |
| `Microsoft.Extensions.Caching.Memory` | 8.0.1 | MIT | transitive | [link](https://dot.net/) |
| `Microsoft.Extensions.Configuration.Abstractions` | 8.0.0 | MIT | transitive | [link](https://dot.net/) |
| `Microsoft.Extensions.Configuration.Binder` | 8.0.0 | MIT | transitive | [link](https://dot.net/) |
| `Microsoft.Extensions.Configuration.CommandLine` | 8.0.0 | MIT | transitive | [link](https://dot.net/) |
| `Microsoft.Extensions.Configuration.EnvironmentVariables` | 8.0.0 | MIT | transitive | [link](https://dot.net/) |
| `Microsoft.Extensions.Configuration.FileExtensions` | 8.0.0 | MIT | transitive | [link](https://dot.net/) |
| `Microsoft.Extensions.Configuration.Json` | 8.0.0 | MIT | transitive | [link](https://dot.net/) |
| `Microsoft.Extensions.Configuration.UserSecrets` | 8.0.0 | MIT | transitive | [link](https://dot.net/) |
| `Microsoft.Extensions.Configuration` | 8.0.0 | MIT | transitive | [link](https://dot.net/) |
| `Microsoft.Extensions.DependencyInjection.Abstractions` | 8.0.0 | MIT | transitive | [link](https://dot.net/) |
| `Microsoft.Extensions.DependencyInjection.Abstractions` | 8.0.2 | MIT | transitive | [link](https://dot.net/) |
| `Microsoft.Extensions.DependencyInjection` | 8.0.0 | MIT | transitive | [link](https://dot.net/) |
| `Microsoft.Extensions.DependencyInjection` | 8.0.1 | MIT | transitive | [link](https://dot.net/) |
| `Microsoft.Extensions.DependencyModel` | 8.0.2 | MIT | transitive | [link](https://dot.net/) |
| `Microsoft.Extensions.Diagnostics.Abstractions` | 8.0.0 | MIT | transitive | [link](https://dot.net/) |
| `Microsoft.Extensions.Diagnostics` | 8.0.0 | MIT | transitive | [link](https://dot.net/) |
| `Microsoft.Extensions.Features` | 8.0.0 | MIT | transitive | [link](https://asp.net/) |
| `Microsoft.Extensions.FileProviders.Abstractions` | 8.0.0 | MIT | transitive | [link](https://dot.net/) |
| `Microsoft.Extensions.FileProviders.Physical` | 8.0.0 | MIT | transitive | [link](https://dot.net/) |
| `Microsoft.Extensions.FileSystemGlobbing` | 9.0.16 | MIT | direct | [link](https://dot.net/) |
| `Microsoft.Extensions.Hosting.Abstractions` | 8.0.0 | MIT | transitive | [link](https://dot.net/) |
| `Microsoft.Extensions.Hosting` | 8.0.0 | MIT | direct | [link](https://dot.net/) |
| `Microsoft.Extensions.Http.Polly` | 8.0.0 | MIT | direct | [link](https://asp.net/) |
| `Microsoft.Extensions.Http` | 8.0.0 | MIT | direct | [link](https://dot.net/) |
| `Microsoft.Extensions.Logging.Abstractions` | 8.0.0 | MIT | direct | [link](https://dot.net/) |
| `Microsoft.Extensions.Logging.Abstractions` | 8.0.2 | MIT | transitive | [link](https://dot.net/) |
| `Microsoft.Extensions.Logging.Configuration` | 8.0.0 | MIT | transitive | [link](https://dot.net/) |
| `Microsoft.Extensions.Logging.Console` | 8.0.0 | MIT | transitive | [link](https://dot.net/) |
| `Microsoft.Extensions.Logging.Debug` | 8.0.0 | MIT | transitive | [link](https://dot.net/) |
| `Microsoft.Extensions.Logging.EventLog` | 8.0.0 | MIT | transitive | [link](https://dot.net/) |
| `Microsoft.Extensions.Logging.EventSource` | 8.0.0 | MIT | transitive | [link](https://dot.net/) |
| `Microsoft.Extensions.Logging` | 8.0.0 | MIT | transitive | [link](https://dot.net/) |
| `Microsoft.Extensions.Logging` | 8.0.1 | MIT | transitive | [link](https://dot.net/) |
| `Microsoft.Extensions.ObjectPool` | 8.0.11 | MIT | transitive | [link](https://asp.net/) |
| `Microsoft.Extensions.Options.ConfigurationExtensions` | 8.0.0 | MIT | transitive | [link](https://dot.net/) |
| `Microsoft.Extensions.Options` | 8.0.2 | MIT | transitive | [link](https://dot.net/) |
| `Microsoft.Extensions.Primitives` | 8.0.0 | MIT | transitive | [link](https://dot.net/) |
| `Microsoft.Net.Http.Headers` | 2.3.0 | https://raw.githubusercontent.com/aspnet/AspNetCore/2.0.0/LICENSE.txt | transitive | [link](https://asp.net/) |
| `Microsoft.NET.Test.Sdk` | 18.0.1 | MIT | direct | [link](https://github.com/microsoft/vstest) |
| `Microsoft.NETCore.Platforms` | 3.1.0 | MIT | transitive | [link](https://github.com/dotnet/corefx) |
| `Microsoft.NETCore.Targets` | 1.1.3 | http://go.microsoft.com/fwlink/?LinkId=329770 | transitive | [link](https://dot.net/) |
| `Microsoft.OpenApi` | 1.6.14 | MIT | transitive | [link](https://github.com/Microsoft/OpenAPI.NET) |
| `Microsoft.TestPlatform.ObjectModel` | 18.0.1 | MIT | transitive | [link](https://github.com/microsoft/vstest) |
| `Microsoft.TestPlatform.TestHost` | 18.0.1 | MIT | transitive | [link](https://github.com/microsoft/vstest) |
| `Microsoft.Win32.Primitives` | 4.3.0 | http://go.microsoft.com/fwlink/?LinkId=329770 | transitive | [link](https://dot.net/) |
| `Microsoft.Win32.Registry` | 5.0.0 | MIT | transitive | [link](https://github.com/dotnet/runtime) |
| `Microsoft.Win32.SystemEvents` | 4.7.0 | MIT | transitive | [link](https://github.com/dotnet/corefx) |
| `MimeTypeCore` | 2.0.4 | see project site | direct | [link](https://github.com/lofcz/MimeTypeCore) |
| `Mono.TextTemplating` | 2.2.1 | MIT | transitive | [link](https://github.com/mono/t4) |
| `Moq` | 4.20.72 | BSD-3-Clause | direct | [link](https://github.com/moq/moq) |
| `NETStandard.Library` | 1.6.1 | http://go.microsoft.com/fwlink/?LinkId=329770 | transitive | [link](https://dot.net/) |
| `Newtonsoft.Json` | 13.0.3 | MIT | transitive | [link](https://www.newtonsoft.com/json) |
| `NLayer` | 1.16.0 | MIT | direct | [link](https://github.com/naudio/NLayer) |
| `NVorbis` | 0.10.5 | see `LICENSE` in package | direct | [link](https://github.com/NVorbis/NVorbis) |
| `Polly.Extensions.Http` | 3.0.0 | BSD-3-Clause | direct | [link](https://github.com/App-vNext/Polly.Extensions.Http) |
| `Polly` | 7.2.4 | BSD-3-Clause | direct | [link](https://github.com/App-vNext/Polly) |
| `Porta.Pty` | 1.0.7 | MIT | direct | [link](https://github.com/tomlm/Porta.Pty) |
| `runtime.debian.8-x64.runtime.native.System.Security.Cryptography.OpenSsl` | 4.3.2 | http://go.microsoft.com/fwlink/?LinkId=329770 | transitive | [link](https://dot.net/) |
| `runtime.fedora.23-x64.runtime.native.System.Security.Cryptography.OpenSsl` | 4.3.2 | http://go.microsoft.com/fwlink/?LinkId=329770 | transitive | [link](https://dot.net/) |
| `runtime.fedora.24-x64.runtime.native.System.Security.Cryptography.OpenSsl` | 4.3.2 | http://go.microsoft.com/fwlink/?LinkId=329770 | transitive | [link](https://dot.net/) |
| `runtime.native.System.IO.Compression` | 4.3.0 | http://go.microsoft.com/fwlink/?LinkId=329770 | transitive | [link](https://dot.net/) |
| `runtime.native.System.Net.Http` | 4.3.0 | http://go.microsoft.com/fwlink/?LinkId=329770 | transitive | [link](https://dot.net/) |
| `runtime.native.System.Security.Cryptography.Apple` | 4.3.0 | http://go.microsoft.com/fwlink/?LinkId=329770 | transitive | [link](https://dot.net/) |
| `runtime.native.System.Security.Cryptography.OpenSsl` | 4.3.2 | http://go.microsoft.com/fwlink/?LinkId=329770 | transitive | [link](https://dot.net/) |
| `runtime.native.System` | 4.3.0 | http://go.microsoft.com/fwlink/?LinkId=329770 | transitive | [link](https://dot.net/) |
| `runtime.opensuse.13.2-x64.runtime.native.System.Security.Cryptography.OpenSsl` | 4.3.2 | http://go.microsoft.com/fwlink/?LinkId=329770 | transitive | [link](https://dot.net/) |
| `runtime.opensuse.42.1-x64.runtime.native.System.Security.Cryptography.OpenSsl` | 4.3.2 | http://go.microsoft.com/fwlink/?LinkId=329770 | transitive | [link](https://dot.net/) |
| `runtime.osx.10.10-x64.runtime.native.System.Security.Cryptography.Apple` | 4.3.0 | http://go.microsoft.com/fwlink/?LinkId=329770 | transitive | [link](https://dot.net/) |
| `runtime.osx.10.10-x64.runtime.native.System.Security.Cryptography.OpenSsl` | 4.3.2 | http://go.microsoft.com/fwlink/?LinkId=329770 | transitive | [link](https://dot.net/) |
| `runtime.rhel.7-x64.runtime.native.System.Security.Cryptography.OpenSsl` | 4.3.2 | http://go.microsoft.com/fwlink/?LinkId=329770 | transitive | [link](https://dot.net/) |
| `runtime.ubuntu.14.04-x64.runtime.native.System.Security.Cryptography.OpenSsl` | 4.3.2 | http://go.microsoft.com/fwlink/?LinkId=329770 | transitive | [link](https://dot.net/) |
| `runtime.ubuntu.16.04-x64.runtime.native.System.Security.Cryptography.OpenSsl` | 4.3.2 | http://go.microsoft.com/fwlink/?LinkId=329770 | transitive | [link](https://dot.net/) |
| `runtime.ubuntu.16.10-x64.runtime.native.System.Security.Cryptography.OpenSsl` | 4.3.2 | http://go.microsoft.com/fwlink/?LinkId=329770 | transitive | [link](https://dot.net/) |
| `Scalar.AspNetCore` | 2.9.0 | MIT | direct | [link](https://scalar.com/) |
| `Serilog.Extensions.Logging` | 8.0.0 | Apache-2.0 | direct | [link](https://github.com/serilog/serilog-extensions-logging) |
| `Serilog.Sinks.TextWriter` | 3.0.0 | Apache-2.0 | direct | [link](http://serilog.net/) |
| `Serilog` | 4.0.0 | Apache-2.0 | transitive | [link](https://serilog.net/) |
| `Sprache` | 2.3.1 | https://github.com/sprache/Sprache/blob/master/licence.txt | transitive | [link](https://github.com/sprache/Sprache) |
| `SQLitePCLRaw.bundle_e_sqlite3` | 2.1.6 | Apache-2.0 | transitive | — |
| `SQLitePCLRaw.core` | 2.1.6 | Apache-2.0 | transitive | — |
| `SQLitePCLRaw.lib.e_sqlite3` | 2.1.6 | Apache-2.0 | transitive | — |
| `SQLitePCLRaw.provider.e_sqlite3` | 2.1.6 | Apache-2.0 | transitive | — |
| `Swashbuckle.AspNetCore.Swagger` | 6.6.2 | MIT | transitive | [link](https://github.com/domaindrivendev/Swashbuckle.AspNetCore) |
| `Swashbuckle.AspNetCore.SwaggerGen` | 6.6.2 | MIT | transitive | [link](https://github.com/domaindrivendev/Swashbuckle.AspNetCore) |
| `Swashbuckle.AspNetCore.SwaggerUI` | 6.6.2 | MIT | transitive | [link](https://github.com/domaindrivendev/Swashbuckle.AspNetCore) |
| `Swashbuckle.AspNetCore` | 6.6.2 | MIT | direct | [link](https://github.com/domaindrivendev/Swashbuckle.AspNetCore) |
| `System.AppContext` | 4.3.0 | http://go.microsoft.com/fwlink/?LinkId=329770 | transitive | [link](https://dot.net/) |
| `System.Buffers` | 4.6.0 | MIT | transitive | [link](https://github.com/dotnet/maintenance-packages) |
| `System.CodeDom` | 4.4.0 | https://github.com/dotnet/corefx/blob/master/LICENSE.TXT | transitive | [link](https://dot.net/) |
| `System.Collections.Concurrent` | 4.3.0 | http://go.microsoft.com/fwlink/?LinkId=329770 | transitive | [link](https://dot.net/) |
| `System.Collections.Immutable` | 6.0.0 | MIT | transitive | [link](https://dot.net/) |
| `System.Collections.Immutable` | 7.0.0 | MIT | transitive | [link](https://dot.net/) |
| `System.Collections.Immutable` | 8.0.0 | MIT | transitive | [link](https://dot.net/) |
| `System.Collections` | 4.3.0 | http://go.microsoft.com/fwlink/?LinkId=329770 | transitive | [link](https://dot.net/) |
| `System.Composition.AttributedModel` | 6.0.0 | MIT | transitive | [link](https://dot.net/) |
| `System.Composition.AttributedModel` | 7.0.0 | MIT | transitive | [link](https://dot.net/) |
| `System.Composition.Convention` | 6.0.0 | MIT | transitive | [link](https://dot.net/) |
| `System.Composition.Convention` | 7.0.0 | MIT | transitive | [link](https://dot.net/) |
| `System.Composition.Hosting` | 6.0.0 | MIT | transitive | [link](https://dot.net/) |
| `System.Composition.Hosting` | 7.0.0 | MIT | transitive | [link](https://dot.net/) |
| `System.Composition.Runtime` | 6.0.0 | MIT | transitive | [link](https://dot.net/) |
| `System.Composition.Runtime` | 7.0.0 | MIT | transitive | [link](https://dot.net/) |
| `System.Composition.TypedParts` | 6.0.0 | MIT | transitive | [link](https://dot.net/) |
| `System.Composition.TypedParts` | 7.0.0 | MIT | transitive | [link](https://dot.net/) |
| `System.Composition` | 6.0.0 | MIT | transitive | [link](https://dot.net/) |
| `System.Composition` | 7.0.0 | MIT | transitive | [link](https://dot.net/) |
| `System.Console` | 4.3.0 | http://go.microsoft.com/fwlink/?LinkId=329770 | transitive | [link](https://dot.net/) |
| `System.Diagnostics.Debug` | 4.3.0 | http://go.microsoft.com/fwlink/?LinkId=329770 | transitive | [link](https://dot.net/) |
| `System.Diagnostics.DiagnosticSource` | 8.0.0 | MIT | transitive | [link](https://dot.net/) |
| `System.Diagnostics.EventLog` | 8.0.0 | MIT | transitive | [link](https://dot.net/) |
| `System.Diagnostics.Tools` | 4.3.0 | http://go.microsoft.com/fwlink/?LinkId=329770 | transitive | [link](https://dot.net/) |
| `System.Diagnostics.Tracing` | 4.3.0 | http://go.microsoft.com/fwlink/?LinkId=329770 | transitive | [link](https://dot.net/) |
| `System.Drawing.Common` | 4.7.0 | MIT | transitive | [link](https://github.com/dotnet/corefx) |
| `System.Globalization.Calendars` | 4.3.0 | http://go.microsoft.com/fwlink/?LinkId=329770 | transitive | [link](https://dot.net/) |
| `System.Globalization.Extensions` | 4.3.0 | http://go.microsoft.com/fwlink/?LinkId=329770 | transitive | [link](https://dot.net/) |
| `System.Globalization` | 4.3.0 | http://go.microsoft.com/fwlink/?LinkId=329770 | transitive | [link](https://dot.net/) |
| `System.IO.Compression.ZipFile` | 4.3.0 | http://go.microsoft.com/fwlink/?LinkId=329770 | transitive | [link](https://dot.net/) |
| `System.IO.Compression` | 4.3.0 | http://go.microsoft.com/fwlink/?LinkId=329770 | transitive | [link](https://dot.net/) |
| `System.IO.FileSystem.Primitives` | 4.3.0 | http://go.microsoft.com/fwlink/?LinkId=329770 | transitive | [link](https://dot.net/) |
| `System.IO.FileSystem` | 4.3.0 | http://go.microsoft.com/fwlink/?LinkId=329770 | transitive | [link](https://dot.net/) |
| `System.IO.Pipelines` | 10.0.0 | MIT | transitive | [link](https://dot.net/) |
| `System.IO.Pipelines` | 6.0.3 | MIT | transitive | [link](https://dot.net/) |
| `System.IO` | 4.3.0 | http://go.microsoft.com/fwlink/?LinkId=329770 | transitive | [link](https://dot.net/) |
| `System.Linq.Expressions` | 4.3.0 | http://go.microsoft.com/fwlink/?LinkId=329770 | transitive | [link](https://dot.net/) |
| `System.Linq` | 4.3.0 | http://go.microsoft.com/fwlink/?LinkId=329770 | transitive | [link](https://dot.net/) |
| `System.Memory` | 4.5.3 | https://github.com/dotnet/corefx/blob/master/LICENSE.TXT | transitive | [link](https://dot.net/) |
| `System.Net.Http` | 4.3.4 | http://go.microsoft.com/fwlink/?LinkId=329770 | transitive | [link](https://dot.net/) |
| `System.Net.Primitives` | 4.3.0 | http://go.microsoft.com/fwlink/?LinkId=329770 | transitive | [link](https://dot.net/) |
| `System.Net.Sockets` | 4.3.0 | http://go.microsoft.com/fwlink/?LinkId=329770 | transitive | [link](https://dot.net/) |
| `System.ObjectModel` | 4.3.0 | http://go.microsoft.com/fwlink/?LinkId=329770 | transitive | [link](https://dot.net/) |
| `System.Private.Uri` | 4.3.2 | http://go.microsoft.com/fwlink/?LinkId=329770 | transitive | [link](https://dot.net/) |
| `System.Reflection.Emit.ILGeneration` | 4.3.0 | http://go.microsoft.com/fwlink/?LinkId=329770 | transitive | [link](https://dot.net/) |
| `System.Reflection.Emit.Lightweight` | 4.3.0 | http://go.microsoft.com/fwlink/?LinkId=329770 | transitive | [link](https://dot.net/) |
| `System.Reflection.Emit` | 4.3.0 | http://go.microsoft.com/fwlink/?LinkId=329770 | transitive | [link](https://dot.net/) |
| `System.Reflection.Extensions` | 4.3.0 | http://go.microsoft.com/fwlink/?LinkId=329770 | transitive | [link](https://dot.net/) |
| `System.Reflection.Metadata` | 6.0.1 | MIT | transitive | [link](https://dot.net/) |
| `System.Reflection.Metadata` | 7.0.0 | MIT | transitive | [link](https://dot.net/) |
| `System.Reflection.Metadata` | 8.0.0 | MIT | transitive | [link](https://dot.net/) |
| `System.Reflection.Primitives` | 4.3.0 | http://go.microsoft.com/fwlink/?LinkId=329770 | transitive | [link](https://dot.net/) |
| `System.Reflection.TypeExtensions` | 4.3.0 | http://go.microsoft.com/fwlink/?LinkId=329770 | transitive | [link](https://dot.net/) |
| `System.Reflection` | 4.3.0 | http://go.microsoft.com/fwlink/?LinkId=329770 | transitive | [link](https://dot.net/) |
| `System.Resources.ResourceManager` | 4.3.0 | http://go.microsoft.com/fwlink/?LinkId=329770 | transitive | [link](https://dot.net/) |
| `System.Runtime.CompilerServices.Unsafe` | 6.0.0 | MIT | transitive | [link](https://dot.net/) |
| `System.Runtime.Extensions` | 4.3.0 | http://go.microsoft.com/fwlink/?LinkId=329770 | transitive | [link](https://dot.net/) |
| `System.Runtime.Handles` | 4.3.0 | http://go.microsoft.com/fwlink/?LinkId=329770 | transitive | [link](https://dot.net/) |
| `System.Runtime.InteropServices.RuntimeInformation` | 4.3.0 | http://go.microsoft.com/fwlink/?LinkId=329770 | transitive | [link](https://dot.net/) |
| `System.Runtime.InteropServices` | 4.3.0 | http://go.microsoft.com/fwlink/?LinkId=329770 | transitive | [link](https://dot.net/) |
| `System.Runtime.Numerics` | 4.3.0 | http://go.microsoft.com/fwlink/?LinkId=329770 | transitive | [link](https://dot.net/) |
| `System.Runtime` | 4.3.1 | http://go.microsoft.com/fwlink/?LinkId=329770 | transitive | [link](https://dot.net/) |
| `System.Security.AccessControl` | 6.0.1 | MIT | transitive | [link](https://dot.net/) |
| `System.Security.Cryptography.Algorithms` | 4.3.0 | http://go.microsoft.com/fwlink/?LinkId=329770 | transitive | [link](https://dot.net/) |
| `System.Security.Cryptography.Cng` | 4.3.0 | http://go.microsoft.com/fwlink/?LinkId=329770 | transitive | [link](https://dot.net/) |
| `System.Security.Cryptography.Csp` | 4.3.0 | http://go.microsoft.com/fwlink/?LinkId=329770 | transitive | [link](https://dot.net/) |
| `System.Security.Cryptography.Encoding` | 4.3.0 | http://go.microsoft.com/fwlink/?LinkId=329770 | transitive | [link](https://dot.net/) |
| `System.Security.Cryptography.OpenSsl` | 4.3.0 | http://go.microsoft.com/fwlink/?LinkId=329770 | transitive | [link](https://dot.net/) |
| `System.Security.Cryptography.Primitives` | 4.3.0 | http://go.microsoft.com/fwlink/?LinkId=329770 | transitive | [link](https://dot.net/) |
| `System.Security.Cryptography.X509Certificates` | 4.3.0 | http://go.microsoft.com/fwlink/?LinkId=329770 | transitive | [link](https://dot.net/) |
| `System.Security.Permissions` | 4.7.0 | MIT | transitive | [link](https://github.com/dotnet/corefx) |
| `System.Security.Principal.Windows` | 5.0.0 | MIT | transitive | [link](https://github.com/dotnet/runtime) |
| `System.Text.Encoding.CodePages` | 6.0.0 | MIT | transitive | [link](https://dot.net/) |
| `System.Text.Encoding.Extensions` | 4.3.0 | http://go.microsoft.com/fwlink/?LinkId=329770 | transitive | [link](https://dot.net/) |
| `System.Text.Encoding` | 4.3.0 | http://go.microsoft.com/fwlink/?LinkId=329770 | transitive | [link](https://dot.net/) |
| `System.Text.Encodings.Web` | 10.0.0 | MIT | transitive | [link](https://dot.net/) |
| `System.Text.Encodings.Web` | 8.0.0 | MIT | transitive | [link](https://dot.net/) |
| `System.Text.Json` | 10.0.0 | MIT | transitive | [link](https://dot.net/) |
| `System.Text.RegularExpressions` | 4.3.1 | http://go.microsoft.com/fwlink/?LinkId=329770 | transitive | [link](https://dot.net/) |
| `System.Threading.Channels` | 6.0.0 | MIT | transitive | [link](https://dot.net/) |
| `System.Threading.Channels` | 7.0.0 | MIT | transitive | [link](https://dot.net/) |
| `System.Threading.Tasks.Extensions` | 4.3.0 | http://go.microsoft.com/fwlink/?LinkId=329770 | transitive | [link](https://dot.net/) |
| `System.Threading.Tasks` | 4.3.0 | http://go.microsoft.com/fwlink/?LinkId=329770 | transitive | [link](https://dot.net/) |
| `System.Threading.Timer` | 4.3.0 | http://go.microsoft.com/fwlink/?LinkId=329770 | transitive | [link](https://dot.net/) |
| `System.Threading` | 4.3.0 | http://go.microsoft.com/fwlink/?LinkId=329770 | transitive | [link](https://dot.net/) |
| `System.ValueTuple` | 4.6.2 | MIT | direct | [link](https://github.com/dotnet/maintenance-packages) |
| `System.Windows.Extensions` | 4.7.0 | MIT | transitive | [link](https://github.com/dotnet/corefx) |
| `System.Xml.ReaderWriter` | 4.3.0 | http://go.microsoft.com/fwlink/?LinkId=329770 | transitive | [link](https://dot.net/) |
| `System.Xml.XDocument` | 4.3.0 | http://go.microsoft.com/fwlink/?LinkId=329770 | transitive | [link](https://dot.net/) |
| `Vanara.Core` | 4.2.1 | MIT | direct | [link](https://github.com/dahall/vanara) |
| `Vanara.PInvoke.Kernel32` | 4.2.1 | MIT | direct | [link](https://github.com/dahall/vanara) |
| `Vanara.PInvoke.Shared` | 4.2.1 | MIT | transitive | [link](https://github.com/dahall/vanara) |
| `Whisper.net.Runtime.Cuda.Linux` | 1.9.0 | MIT | direct | [link](https://github.com/sandrohanea/whisper.net) |
| `Whisper.net.Runtime.Metal` | 1.9.0 | MIT | direct | [link](https://github.com/sandrohanea/whisper.net) |
| `Whisper.net.Runtime` | 1.9.0 | MIT | direct | [link](https://github.com/sandrohanea/whisper.net) |
| `Whisper.net` | 1.9.0 | see `LICENSE` in package | direct | [link](https://github.com/sandrohanea/whisper.net) |
| `xunit.abstractions` | 2.0.3 | https://raw.githubusercontent.com/xunit/xunit/master/license.txt | transitive | [link](https://github.com/xunit/xunit) |
| `xunit.analyzers` | 1.18.0 | Apache-2.0 | transitive | — |
| `xunit.assert` | 2.9.3 | Apache-2.0 | transitive | — |
| `xunit.core` | 2.9.3 | Apache-2.0 | transitive | — |
| `xunit.extensibility.core` | 2.9.3 | Apache-2.0 | transitive | — |
| `xunit.extensibility.execution` | 2.9.3 | Apache-2.0 | transitive | — |
| `xunit.runner.visualstudio` | 3.1.5 | Apache-2.0 | direct | — |
| `xunit` | 2.9.3 | Apache-2.0 | direct | — |

## npm dependencies (production)

| Package | Version | License |
|---|---|---|
| `@codingame/monaco-vscode-api` | 25.1.2 | MIT |
| `@codingame/monaco-vscode-base-service-override` | 25.1.2 | MIT |
| `@codingame/monaco-vscode-bulk-edit-service-override` | 25.1.2 | MIT |
| `@codingame/monaco-vscode-configuration-service-override` | 25.1.2 | MIT |
| `@codingame/monaco-vscode-editor-api` | 25.1.2 | MIT |
| `@codingame/monaco-vscode-editor-service-override` | 25.1.2 | MIT |
| `@codingame/monaco-vscode-environment-service-override` | 25.1.2 | MIT |
| `@codingame/monaco-vscode-extension-api` | 25.1.2 | MIT |
| `@codingame/monaco-vscode-extensions-service-override` | 25.1.2 | MIT |
| `@codingame/monaco-vscode-files-service-override` | 25.1.2 | MIT |
| `@codingame/monaco-vscode-host-service-override` | 25.1.2 | MIT |
| `@codingame/monaco-vscode-keybindings-service-override` | 25.1.2 | MIT |
| `@codingame/monaco-vscode-language-pack-cs` | 25.1.2 | MIT |
| `@codingame/monaco-vscode-language-pack-de` | 25.1.2 | MIT |
| `@codingame/monaco-vscode-language-pack-es` | 25.1.2 | MIT |
| `@codingame/monaco-vscode-language-pack-fr` | 25.1.2 | MIT |
| `@codingame/monaco-vscode-language-pack-it` | 25.1.2 | MIT |
| `@codingame/monaco-vscode-language-pack-ja` | 25.1.2 | MIT |
| `@codingame/monaco-vscode-language-pack-ko` | 25.1.2 | MIT |
| `@codingame/monaco-vscode-language-pack-pl` | 25.1.2 | MIT |
| `@codingame/monaco-vscode-language-pack-pt-br` | 25.1.2 | MIT |
| `@codingame/monaco-vscode-language-pack-qps-ploc` | 25.1.2 | MIT |
| `@codingame/monaco-vscode-language-pack-ru` | 25.1.2 | MIT |
| `@codingame/monaco-vscode-language-pack-tr` | 25.1.2 | MIT |
| `@codingame/monaco-vscode-language-pack-zh-hans` | 25.1.2 | MIT |
| `@codingame/monaco-vscode-language-pack-zh-hant` | 25.1.2 | MIT |
| `@codingame/monaco-vscode-languages-service-override` | 25.1.2 | MIT |
| `@codingame/monaco-vscode-layout-service-override` | 25.1.2 | MIT |
| `@codingame/monaco-vscode-localization-service-override` | 25.1.2 | MIT |
| `@codingame/monaco-vscode-log-service-override` | 25.1.2 | MIT |
| `@codingame/monaco-vscode-model-service-override` | 25.1.2 | MIT |
| `@codingame/monaco-vscode-monarch-service-override` | 25.1.2 | MIT |
| `@codingame/monaco-vscode-quickaccess-service-override` | 25.1.2 | MIT |
| `@codingame/monaco-vscode-standalone-languages` | 25.1.2 | MIT |
| `@codingame/monaco-vscode-textmate-service-override` | 25.1.2 | MIT |
| `@codingame/monaco-vscode-theme-defaults-default-extension` | 25.1.2 | MIT |
| `@codingame/monaco-vscode-theme-service-override` | 25.1.2 | MIT |
| `@codingame/monaco-vscode-view-banner-service-override` | 25.1.2 | MIT |
| `@codingame/monaco-vscode-view-common-service-override` | 25.1.2 | MIT |
| `@codingame/monaco-vscode-view-status-bar-service-override` | 25.1.2 | MIT |
| `@codingame/monaco-vscode-view-title-bar-service-override` | 25.1.2 | MIT |
| `@codingame/monaco-vscode-views-service-override` | 25.1.2 | MIT |
| `@codingame/monaco-vscode-workbench-service-override` | 25.1.2 | MIT |
| `@dnd-kit/accessibility` | 3.1.1 | MIT |
| `@dnd-kit/core` | 6.3.1 | MIT |
| `@dnd-kit/sortable` | 10.0.0 | MIT |
| `@dnd-kit/utilities` | 3.2.2 | MIT |
| `@floating-ui/core` | 1.8.0 | MIT |
| `@floating-ui/dom` | 1.8.0 | MIT |
| `@floating-ui/react` | 0.27.20 | MIT |
| `@floating-ui/react-dom` | 2.1.9 | MIT |
| `@floating-ui/utils` | 0.2.12 | MIT |
| `@microsoft/signalr` | 8.0.17 | MIT |
| `@pixi/colord` | 2.9.6 | MIT |
| `@pixi/sound` | 6.0.1 | MIT |
| `@react-buddy/ide-toolbox` | 2.5.0 | Apache-2.0 |
| `@typefox/monaco-editor-react` | 7.7.0 | MIT |
| `@types/debug` | 4.1.13 | MIT |
| `@types/earcut` | 3.0.0 | MIT |
| `@types/estree` | 1.0.9 | MIT |
| `@types/estree-jsx` | 1.0.5 | MIT |
| `@types/hast` | 3.0.4 | MIT |
| `@types/mdast` | 4.0.4 | MIT |
| `@types/ms` | 2.1.0 | MIT |
| `@types/prop-types` | 15.7.15 | MIT |
| `@types/react` | 18.3.31 | MIT |
| `@types/trusted-types` | 2.0.7 | MIT |
| `@types/unist` | 3.0.3 | MIT |
| `@ungap/structured-clone` | 1.3.2 | ISC |
| `@vscode/iconv-lite-umd` | 0.7.1 | MIT |
| `@webgpu/types` | 0.1.71 | BSD-3-Clause |
| `@xmldom/xmldom` | 0.8.13 | MIT |
| `@xterm/addon-attach` | 0.12.0 | MIT |
| `@xterm/addon-fit` | 0.11.0 | MIT |
| `@xterm/addon-webgl` | 0.19.0 | MIT |
| `@xterm/xterm` | 6.0.0 | MIT |
| `abort-controller` | 3.0.0 | MIT |
| `agent-base` | 6.0.2 | MIT |
| `asynckit` | 0.4.0 | MIT |
| `axios` | 1.18.1 | MIT |
| `bail` | 2.0.2 | MIT |
| `balanced-match` | 1.0.2 | MIT |
| `brace-expansion` | 2.1.1 | MIT |
| `call-bind-apply-helpers` | 1.0.2 | MIT |
| `ccount` | 2.0.1 | MIT |
| `character-entities` | 2.0.2 | MIT |
| `character-entities-html4` | 2.1.0 | MIT |
| `character-entities-legacy` | 3.0.0 | MIT |
| `character-reference-invalid` | 2.0.1 | MIT |
| `clsx` | 2.1.1 | MIT |
| `combined-stream` | 1.0.8 | MIT |
| `comma-separated-tokens` | 2.0.3 | MIT |
| `csstype` | 3.2.3 | MIT |
| `debug` | 4.4.3 | MIT |
| `decode-named-character-reference` | 1.3.0 | MIT |
| `delayed-stream` | 1.0.0 | MIT |
| `dequal` | 2.0.3 | MIT |
| `devlop` | 1.1.0 | MIT |
| `dompurify` | 3.3.1 | (MPL-2.0 OR Apache-2.0) |
| `dunder-proto` | 1.0.1 | MIT |
| `earcut` | 3.2.1 | ISC |
| `emoji-mart` | 5.6.0 | MIT |
| `emoji-picker-react` | 4.19.1 | MIT |
| `es-define-property` | 1.0.1 | MIT |
| `es-errors` | 1.3.0 | MIT |
| `es-object-atoms` | 1.1.2 | MIT |
| `es-set-tostringtag` | 2.1.0 | MIT |
| `escape-string-regexp` | 5.0.0 | MIT |
| `estree-util-is-identifier-name` | 3.0.0 | MIT |
| `event-target-shim` | 5.0.1 | MIT |
| `eventemitter3` | 5.0.4 | MIT |
| `eventsource` | 2.0.2 | MIT |
| `extend` | 3.0.2 | MIT |
| `fetch-cookie` | 2.2.0 | Unlicense |
| `flairup` | 1.0.0 | MIT |
| `follow-redirects` | 1.16.0 | MIT |
| `form-data` | 4.0.6 | MIT |
| `function-bind` | 1.1.2 | MIT |
| `get-intrinsic` | 1.3.0 | MIT |
| `get-proto` | 1.0.1 | MIT |
| `gifuct-js` | 2.1.2 | MIT |
| `gopd` | 1.2.0 | MIT |
| `has-symbols` | 1.1.0 | MIT |
| `has-tostringtag` | 1.0.2 | MIT |
| `hasown` | 2.0.4 | MIT |
| `hast-util-is-element` | 3.0.0 | MIT |
| `hast-util-to-jsx-runtime` | 2.3.6 | MIT |
| `hast-util-to-text` | 4.0.2 | MIT |
| `hast-util-whitespace` | 3.0.0 | MIT |
| `highlight.js` | 11.11.1 | BSD-3-Clause |
| `html-url-attributes` | 3.0.1 | MIT |
| `https-proxy-agent` | 5.0.1 | MIT |
| `inline-style-parser` | 0.2.7 | MIT |
| `is-alphabetical` | 2.0.1 | MIT |
| `is-alphanumerical` | 2.0.1 | MIT |
| `is-decimal` | 2.0.1 | MIT |
| `is-hexadecimal` | 2.0.1 | MIT |
| `is-plain-obj` | 4.1.0 | MIT |
| `ismobilejs` | 1.1.1 | MIT |
| `js-binary-schema-parser` | 2.0.3 | MIT |
| `js-tokens` | 4.0.0 | MIT |
| `jschardet` | 3.1.4 | LGPL-2.1+ |
| `longest-streak` | 3.1.0 | MIT |
| `loose-envify` | 1.4.0 | MIT |
| `lowlight` | 3.3.0 | MIT |
| `lucide-react` | 1.23.0 | ISC |
| `markdown-table` | 3.0.4 | MIT |
| `marked` | 14.0.0 | MIT |
| `math-intrinsics` | 1.1.0 | MIT |
| `mdast-util-find-and-replace` | 3.0.2 | MIT |
| `mdast-util-from-markdown` | 2.0.3 | MIT |
| `mdast-util-gfm` | 3.1.0 | MIT |
| `mdast-util-gfm-autolink-literal` | 2.0.1 | MIT |
| `mdast-util-gfm-footnote` | 2.1.0 | MIT |
| `mdast-util-gfm-strikethrough` | 2.0.0 | MIT |
| `mdast-util-gfm-table` | 2.0.0 | MIT |
| `mdast-util-gfm-task-list-item` | 2.0.0 | MIT |
| `mdast-util-mdx-expression` | 2.0.1 | MIT |
| `mdast-util-mdx-jsx` | 3.2.0 | MIT |
| `mdast-util-mdxjs-esm` | 2.0.1 | MIT |
| `mdast-util-phrasing` | 4.1.0 | MIT |
| `mdast-util-to-hast` | 13.2.1 | MIT |
| `mdast-util-to-markdown` | 2.1.2 | MIT |
| `mdast-util-to-string` | 4.0.0 | MIT |
| `micromark` | 4.0.2 | MIT |
| `micromark-core-commonmark` | 2.0.3 | MIT |
| `micromark-extension-gfm` | 3.0.0 | MIT |
| `micromark-extension-gfm-autolink-literal` | 2.1.0 | MIT |
| `micromark-extension-gfm-footnote` | 2.1.0 | MIT |
| `micromark-extension-gfm-strikethrough` | 2.1.0 | MIT |
| `micromark-extension-gfm-table` | 2.1.1 | MIT |
| `micromark-extension-gfm-tagfilter` | 2.0.0 | MIT |
| `micromark-extension-gfm-task-list-item` | 2.1.0 | MIT |
| `micromark-factory-destination` | 2.0.1 | MIT |
| `micromark-factory-label` | 2.0.1 | MIT |
| `micromark-factory-space` | 2.0.1 | MIT |
| `micromark-factory-title` | 2.0.1 | MIT |
| `micromark-factory-whitespace` | 2.0.1 | MIT |
| `micromark-util-character` | 2.1.1 | MIT |
| `micromark-util-chunked` | 2.0.1 | MIT |
| `micromark-util-classify-character` | 2.0.1 | MIT |
| `micromark-util-combine-extensions` | 2.0.1 | MIT |
| `micromark-util-decode-numeric-character-reference` | 2.0.2 | MIT |
| `micromark-util-decode-string` | 2.0.1 | MIT |
| `micromark-util-encode` | 2.0.1 | MIT |
| `micromark-util-html-tag-name` | 2.0.1 | MIT |
| `micromark-util-normalize-identifier` | 2.0.1 | MIT |
| `micromark-util-resolve-all` | 2.0.1 | MIT |
| `micromark-util-sanitize-uri` | 2.0.1 | MIT |
| `micromark-util-subtokenize` | 2.1.0 | MIT |
| `micromark-util-symbol` | 2.0.1 | MIT |
| `micromark-util-types` | 2.0.2 | MIT |
| `mime-db` | 1.52.0 | MIT |
| `mime-types` | 2.1.35 | MIT |
| `minimatch` | 5.1.9 | ISC |
| `monaco-editor` | 25.1.2 | MIT |
| `monaco-languageclient` | 10.7.0 | MIT |
| `ms` | 2.1.3 | MIT |
| `node-fetch` | 2.7.0 | MIT |
| `parse-entities` | 4.0.2 | MIT |
| `parse-entities/@types/unist` | 2.0.11 | MIT |
| `parse-svg-path` | 0.2.0 | MIT |
| `pixi.js` | 8.19.0 | MIT |
| `property-information` | 7.2.0 | MIT |
| `proxy-from-env` | 2.1.0 | MIT |
| `psl` | 1.15.0 | MIT |
| `punycode` | 2.3.1 | MIT |
| `querystringify` | 2.2.0 | MIT |
| `react` | 18.3.1 | MIT |
| `react-dom` | 18.3.1 | MIT |
| `react-markdown` | 10.1.0 | MIT |
| `rehype-highlight` | 7.0.2 | MIT |
| `remark-gfm` | 4.0.1 | MIT |
| `remark-parse` | 11.0.0 | MIT |
| `remark-rehype` | 11.1.2 | MIT |
| `remark-stringify` | 11.0.0 | MIT |
| `requires-port` | 1.0.0 | MIT |
| `scheduler` | 0.23.2 | MIT |
| `set-cookie-parser` | 2.7.2 | MIT |
| `space-separated-tokens` | 2.0.2 | MIT |
| `stringify-entities` | 4.0.4 | MIT |
| `style-to-js` | 1.1.21 | MIT |
| `style-to-object` | 1.0.14 | MIT |
| `tabbable` | 6.5.0 | MIT |
| `tiny-lru` | 11.4.7 | BSD-3-Clause |
| `tough-cookie` | 4.1.4 | BSD-3-Clause |
| `tr46` | 0.0.3 | MIT |
| `trim-lines` | 3.0.1 | MIT |
| `trough` | 2.2.0 | MIT |
| `tslib` | 2.8.1 | 0BSD |
| `unified` | 11.0.5 | MIT |
| `unist-util-find-after` | 5.0.0 | MIT |
| `unist-util-is` | 6.0.1 | MIT |
| `unist-util-position` | 5.0.0 | MIT |
| `unist-util-stringify-position` | 4.0.0 | MIT |
| `unist-util-visit` | 5.1.0 | MIT |
| `unist-util-visit-parents` | 6.0.2 | MIT |
| `universalify` | 0.2.0 | MIT |
| `untitled-pixi-live2d-engine` | 1.2.2 | MIT |
| `url-parse` | 1.5.10 | MIT |
| `use-sync-external-store` | 1.6.0 | MIT |
| `vfile` | 6.0.3 | MIT |
| `vfile-message` | 4.0.3 | MIT |
| `vscode` | 25.1.2 | MIT |
| `vscode-jsonrpc` | 8.2.0 | MIT |
| `vscode-languageclient` | 9.0.1 | MIT |
| `vscode-languageclient/semver` | 7.8.5 | ISC |
| `vscode-languageserver-protocol` | 3.17.5 | MIT |
| `vscode-languageserver-types` | 3.17.5 | MIT |
| `vscode-ws-jsonrpc` | 3.5.0 | MIT |
| `vscode-ws-jsonrpc/vscode-jsonrpc` | 8.2.1 | MIT |
| `webidl-conversions` | 3.0.1 | BSD-2-Clause |
| `whatwg-url` | 5.0.0 | MIT |
| `ws` | 7.5.11 | MIT |
| `zustand` | 4.5.7 | MIT |
| `zwitch` | 2.0.4 | MIT |
