// SPDX-License-Identifier: AGPL-3.0-or-later
using SilexGis.Api.Tests.Support;

namespace SilexGis.Api.Tests;

/// <summary>
/// The executor conformance suite with its steps on another machine, whose runner hands each result
/// back as an object, as the survey compiler's does; <see cref="RemoteWorkerConformanceTests"/> has the other kind.
/// </summary>
public sealed class RemoteWorkerObjectResultConformanceTests(PostgresFixture postgres)
    : RemoteWorkerConformance(postgres, resultAsObject: true), IClassFixture<PostgresFixture>;
