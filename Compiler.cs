namespace System.Runtime.CompilerServices
{
    [AttributeUsage(AttributeTargets.All, Inherited = false)]
    internal sealed class NullableAttribute : Attribute
    {
        public readonly byte[] NullableFlags;
        public NullableAttribute(byte value) => NullableFlags = new[] { value };
        public NullableAttribute(byte[] value) => NullableFlags = value;
    }
}
