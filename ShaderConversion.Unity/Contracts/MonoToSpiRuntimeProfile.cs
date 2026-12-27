namespace ShaderConversion.Unity
{
    /// <summary>Explicit experimental native binding profile. No value changes default runtime or preview admission.</summary>
    public enum MonoToSpiRuntimeProfile
    {
        /// <summary>One original-MONO 2019.3 SM4 static ForwardBase renderer, native VS cb0/176 and cb1/1056, VP array at byte 512. Requires separate native qualification; not general admission.</summary>
        ExperimentalOriginalMono2019_3Sm4ForwardBaseSpi = 1
    }
}
