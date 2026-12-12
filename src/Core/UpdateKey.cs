namespace PCCheckup.Core
{
    /// <summary>
    /// The public half of the update signing key, made by release.ps1 -CreateKey. It's safe to share.
    /// Changing it cuts off every installed copy from updates.
    /// </summary>
    public static class UpdateKey
    {
        public const string Public = "<RSAKeyValue><Modulus>y80vxuCQ0xuu0b1mOytWWVrtMlsARd4dHGXh9LDx3HquudEsSaNPAk943JUxBNnz2AdahSsa56Kixb7uIoAWSjOv8w1hNCGc9DMQeiHRmSIflFUTbDflIupK3DGe8kUouqAq0BD7nQ5PI0HAcnOhHIROWce6T63KZzG81sjVHIZhnBn9/R3V7b9kcz1p2eA6qhY6+rcRaoFaniceI94HPAFG/1F7aaEha2Z7FgMgV5myNMTf072mC9JtuhzcMHbFCxLUjjhgBgpZo/dNZZYCT3kJDTXJQXpMltlNGiZhAl+WnnTQmO+Hu4rxOEm5YBfVDFS/HU/0mjLImqYr7sDyp8yBw6HrNt9ZzNCCy2GgJqZAML+Tk6Ir/GgWwGTATTUwjuEvTT+eNgasgyUoiUC6IVHtgkx1ct5EClnC0PrXPnmrDFmGKjSlUQw645qTFxHBNVddd4dzeX2HF0VtjutxR+4etPIZQtzD22+dGZMgErBUG+WoLv1vf2/1GD0J0A4N</Modulus><Exponent>AQAB</Exponent></RSAKeyValue>";
    }
}
