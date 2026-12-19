# Third-Party Notices

This file covers dependencies resolved for the ProtoSim desktop, runtime, and server distributions.

## DNP3 / Step Function I/O

- Package: `dnp3/1.8.0`
- License: Step Function I/O proprietary license agreement (non-commercial and non-production use only)
- Full package license: `THIRD-PARTY-DNP3-LICENSE.txt`

The package may not be used in a commercial or production application or redistributed without a separate written agreement from Step Function I/O. DNP3 support makes MIT licensing unavailable for ProtoSim distributions that include this package.

## MIT-licensed packages

Copyright notices and package identities:

- Avalonia packages 12.2.1 (Avalonia, BuildServices 12.0.0, Controls.DataGrid 12.1.2, Desktop, Fonts.Inter, FreeDesktop, FreeDesktop.AtSpi, HarfBuzz, Native, Remote.Protocol, Skia, Themes.Fluent, Win32, X11): Copyright 2013-2026 The AvaloniaUI Project.
- BACnet 4.0.0: Copyright (c) 2017-2026 Ela-compil sp. z o.o. and contributors.
- BitFaster.Caching 2.6.1: Copyright (c) 2020 Alex Peck.
- HarfbuzzSharp 3.119.4 and native assets: Copyright (c) Microsoft Corporation.
- Lextm.SharpSnmpLib 12.5.9: Copyright (c) 2008-2024 Malcolm Crowe, Lex Li, and contributors.
- MicroCom.Runtime 0.11.7: Copyright 2021 Nikita Tsukanov.
- Microsoft .NET packages at the resolved 10.0/11.0 versions, including Bcl.TimeProvider, Extensions, Hosting, Logging, Options, System.Diagnostics, System.DirectoryServices, System.IO.Ports/Pipelines, System.Text.Json, System.Threading, and System.ServiceProcess: Copyright (c) Microsoft Corporation.
- MQTTnet 5.2.0.1603 and MQTTnet.Server 5.2.0.1603: Copyright (c) .NET Foundation and Contributors.
- OPC Foundation NetStandard OPC UA packages 2.0.3 (Client, Configuration, Core, Core.Schema, Core.Types, Security.Certificates, Server, Types): Copyright (c) 2005-2026 OPC Foundation / OPC Federation AISBL.
- SkiaSharp 3.119.4 and native assets: Copyright (c) Microsoft Corporation.
- Tmds.DBus.Protocol 0.95.2: Copyright Tom Deseyn.
- System.IO.Ports native runtime packages for Android, Linux, macOS, Mac Catalyst, and Windows-compatible runtime targets 11.0.1: Copyright (c) Microsoft Corporation.

### MIT License text

Permission is hereby granted, free of charge, to any person obtaining a copy of this software and associated documentation files (the "Software"), to deal in the Software without restriction, including without limitation the rights to use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons to whom the Software is furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.

## BSD-3-Clause packages

- Polly.Core 8.4.2, Polly.Extensions 8.4.2, Polly.RateLimiting 8.4.2: Copyright (c) 2024, App vNext.

Redistribution and use in source and binary forms, with or without modification, are permitted provided that the following conditions are met:

1. Redistributions of source code must retain the above copyright notice, this list of conditions and the following disclaimer.
2. Redistributions in binary form must reproduce the above copyright notice, this list of conditions and the following disclaimer in the documentation and/or other materials provided with the distribution.
3. Neither the name of the copyright holder nor the names of its contributors may be used to endorse or promote products derived from this software without specific prior written permission.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS" AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT HOLDER OR CONTRIBUTORS BE LIABLE FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES; LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.

## Inter font (web UI)

The server's web UI ships the Inter font (`src/ProtoSim.Server/Web/Inter-*.woff2`, taken from Avalonia.Fonts.Inter 12.2.1) so it looks the same as the desktop app. Copyright 2020 The Inter Project Authors (https://github.com/rsms/inter). Licensed under the SIL Open Font License, Version 1.1 (https://openfontlicense.org).

## Avalonia ANGLE native package

`Avalonia.Angle.Windows.Natives/2.1.27548.20260419` includes ANGLE and is licensed under the BSD-style license reproduced below:

Copyright 2018 The ANGLE Project Authors. All rights reserved.

Redistribution and use in source and binary forms, with or without modification, are permitted provided that the following conditions are met:

1. Redistributions of source code must retain the above copyright notice, this list of conditions and the following disclaimer.
2. Redistributions in binary form must reproduce the above copyright notice, this list of conditions and the following disclaimer in the documentation and/or other materials provided with the distribution.
3. Neither the name of TransGaming Inc., Google Inc., 3DLabs Inc. Ltd., nor the names of their contributors may be used to endorse or promote products derived from this software without specific prior written permission.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS" AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT OWNER OR CONTRIBUTORS BE LIABLE FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES; LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.

## Complete resolved package inventory

The following package versions were resolved across the desktop, runtime, and server release graphs:

Avalonia.Angle.Windows.Natives/2.1.27548.20260419; Avalonia.BuildServices/12.0.0; Avalonia.Controls.DataGrid/12.1.2; Avalonia.Desktop/12.2.1; Avalonia.Fonts.Inter/12.2.1; Avalonia.FreeDesktop.AtSpi/12.2.1; Avalonia.FreeDesktop/12.2.1; Avalonia.HarfBuzz/12.2.1; Avalonia.Native/12.2.1; Avalonia.Remote.Protocol/12.2.1; Avalonia.Skia/12.2.1; Avalonia.Themes.Fluent/12.2.1; Avalonia.Win32/12.2.1; Avalonia.X11/12.2.1; Avalonia/12.2.1; BACnet/4.0.0; BitFaster.Caching/2.6.1; HarfBuzzSharp/3.119.4; HarfBuzzSharp.NativeAssets.Linux/3.119.4; HarfBuzzSharp.NativeAssets.macOS/3.119.4; HarfBuzzSharp.NativeAssets.WebAssembly/3.119.4; HarfBuzzSharp.NativeAssets.Win32/3.119.4; Lextm.SharpSnmpLib/12.5.9; MicroCom.Runtime/0.11.7; Microsoft.Bcl.TimeProvider/11.0.0; Microsoft.Extensions.AmbientMetadata.Application/11.0.0; Microsoft.Extensions.Compliance.Abstractions/11.0.0; Microsoft.Extensions.Compliance.Redaction/11.0.0; Microsoft.Extensions.Configuration/11.0.0, 11.0.1; Microsoft.Extensions.Configuration.Abstractions/11.0.0, 11.0.1; Microsoft.Extensions.Configuration.Binder/11.0.0, 11.0.1; Microsoft.Extensions.Configuration.CommandLine/11.0.1; Microsoft.Extensions.Configuration.EnvironmentVariables/11.0.1; Microsoft.Extensions.Configuration.FileExtensions/11.0.1; Microsoft.Extensions.Configuration.Json/11.0.1; Microsoft.Extensions.Configuration.UserSecrets/11.0.1; Microsoft.Extensions.DependencyInjection/11.0.0, 11.0.1; Microsoft.Extensions.DependencyInjection.Abstractions/11.0.0, 11.0.1; Microsoft.Extensions.DependencyInjection.AutoActivation/11.0.0; Microsoft.Extensions.Diagnostics/11.0.0, 11.0.1; Microsoft.Extensions.Diagnostics.Abstractions/11.0.0, 11.0.1; Microsoft.Extensions.Diagnostics.ExceptionSummarization/11.0.0; Microsoft.Extensions.FileProviders.Abstractions/11.0.0, 11.0.1; Microsoft.Extensions.FileProviders.Physical/11.0.1; Microsoft.Extensions.FileSystemGlobbing/11.0.1; Microsoft.Extensions.Hosting/11.0.1; Microsoft.Extensions.Hosting.Abstractions/11.0.0, 11.0.1; Microsoft.Extensions.Hosting.Systemd/11.0.1; Microsoft.Extensions.Hosting.WindowsServices/11.0.1; Microsoft.Extensions.Http/11.0.0; Microsoft.Extensions.Http.Diagnostics/11.0.0; Microsoft.Extensions.Http.Resilience/11.0.0; Microsoft.Extensions.Logging/11.0.0, 11.0.1; Microsoft.Extensions.Logging.Abstractions/11.0.0, 11.0.1; Microsoft.Extensions.Logging.Configuration/10.0.15, 11.0.1; Microsoft.Extensions.Logging.Console/11.0.1; Microsoft.Extensions.Logging.Debug/11.0.1; Microsoft.Extensions.Logging.EventLog/11.0.1; Microsoft.Extensions.Logging.EventSource/11.0.1; Microsoft.Extensions.ObjectPool/10.0.15; Microsoft.Extensions.Options/11.0.0, 11.0.1; Microsoft.Extensions.Options.ConfigurationExtensions/11.0.0, 11.0.1; Microsoft.Extensions.Primitives/11.0.0, 11.0.1; Microsoft.Extensions.Resilience/11.0.0; Microsoft.Extensions.Telemetry/11.0.0; Microsoft.Extensions.Telemetry.Abstractions/11.0.0; MQTTnet.Server/5.2.0.1603; MQTTnet/5.2.0.1603; OPCFoundation.NetStandard.Opc.Ua.Client/2.0.3; OPCFoundation.NetStandard.Opc.Ua.Configuration/2.0.3; OPCFoundation.NetStandard.Opc.Ua.Core/2.0.3; OPCFoundation.NetStandard.Opc.Ua.Core.Schema/2.0.3; OPCFoundation.NetStandard.Opc.Ua.Core.Types/2.0.3; OPCFoundation.NetStandard.Opc.Ua.Security.Certificates/2.0.3; OPCFoundation.NetStandard.Opc.Ua.Server/2.0.3; OPCFoundation.NetStandard.Opc.Ua.Types/2.0.3; Polly.Core/8.4.2; Polly.Extensions/8.4.2; Polly.RateLimiting/8.4.2; runtime.native.System.IO.Ports/11.0.1; runtime.android-arm.runtime.native.System.IO.Ports/11.0.1; runtime.android-arm64.runtime.native.System.IO.Ports/11.0.1; runtime.android-x64.runtime.native.System.IO.Ports/11.0.1; runtime.android-x86.runtime.native.System.IO.Ports/11.0.1; runtime.linux-arm.runtime.native.System.IO.Ports/11.0.1; runtime.linux-arm64.runtime.native.System.IO.Ports/11.0.1; runtime.linux-bionic-arm64.runtime.native.System.IO.Ports/11.0.1; runtime.linux-bionic-x64.runtime.native.System.IO.Ports/11.0.1; runtime.linux-musl-arm.runtime.native.System.IO.Ports/11.0.1; runtime.linux-musl-arm64.runtime.native.System.IO.Ports/11.0.1; runtime.linux-musl-x64.runtime.native.System.IO.Ports/11.0.1; runtime.linux-x64.runtime.native.System.IO.Ports/11.0.1; runtime.maccatalyst-arm64.runtime.native.System.IO.Ports/11.0.1; runtime.maccatalyst-x64.runtime.native.System.IO.Ports/11.0.1; runtime.osx-arm64.runtime.native.System.IO.Ports/11.0.1; runtime.osx-x64.runtime.native.System.IO.Ports/11.0.1; SkiaSharp/3.119.4; SkiaSharp.NativeAssets.Linux/3.119.4; SkiaSharp.NativeAssets.macOS/3.119.4; SkiaSharp.NativeAssets.WebAssembly/3.119.4; SkiaSharp.NativeAssets.Win32/3.119.4; System.Diagnostics.DiagnosticSource/11.0.0, 11.0.1; System.Diagnostics.EventLog/11.0.1; System.DirectoryServices/11.0.1; System.Formats.Asn1/11.0.0; System.IO.Pipelines/11.0.1; System.IO.Ports/11.0.1; System.ServiceProcess.ServiceController/11.0.1; System.Text.Encodings.Web/11.0.1; System.Text.Json/11.0.1; System.Threading.Channels/11.0.0; System.Threading.RateLimiting/11.0.0; Tmds.DBus.Protocol/0.95.2.

## Test-source dependencies

Test projects use coverlet.collector 10.1.1, Microsoft.NET.Test.Sdk 18.13.0, Microsoft.CodeCoverage 18.13.0, Microsoft.TestPlatform packages 18.13.0, Microsoft.Testing packages 2.5.3, and xUnit v3/xUnit runner packages 4.0.4/4.0.2. The xUnit packages are Apache-2.0; the Microsoft and coverlet packages are MIT. Test-only dependencies are governed by their respective license texts and Apache-2.0 is available at https://www.apache.org/licenses/LICENSE-2.0.
