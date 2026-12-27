using System;

namespace ShaderConversion.Unity
{
    internal static class BeatSaberRenderingContract
    {
        private static readonly Guid BeatSaber1453 = new Guid("1c049ae5-5be1-41ec-9b78-6bc6aaa85139");
        private static readonly Guid BeatSaber1460 = new Guid("87690a01-a973-43dc-bb9c-38cfd2cc0014");

        internal static bool SupportsLightAndBloomProducers(Guid moduleVersionId)
            => moduleVersionId == BeatSaber1453 || moduleVersionId == BeatSaber1460;
    }
}
