using System.Runtime.CompilerServices;

// The Unity adapter consumes the backend's typed metadata parsers without making
// serialized program implementation details part of the public library contract.
[assembly: InternalsVisibleTo("ShaderConversion.Unity")]
