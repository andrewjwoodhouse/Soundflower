namespace Soundflower.Audio
{
    public sealed class AudioDeviceInfo
    {
        public string Id { get; }
        public string Name { get; }
        public bool IsDefault { get; }
        public EDataFlow DataFlow { get; }

        public AudioDeviceInfo(string id, string name, bool isDefault, EDataFlow dataFlow)
        {
            Id = id;
            Name = name;
            IsDefault = isDefault;
            DataFlow = dataFlow;
        }

        public override string ToString() => Name;
    }
}

