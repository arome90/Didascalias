using AYellowpaper.SerializedCollections;
using UnityEngine;

public class ClassSFXManager : Singleton<ClassSFXManager>
{
    [SerializeField]
    SerializedDictionary<string, AudioSource> _audioKeyToSource = new SerializedDictionary<string, AudioSource>();

    protected override void Awake()
    {
        _destroyOnLoad = true;

        base.Awake();
    }

    public void PlaySound(string soundName)
    {
        if (_audioKeyToSource != null && _audioKeyToSource.ContainsKey(soundName))
        {
            AudioSource source = _audioKeyToSource[soundName];
            if (source != null && source.clip != null) source.Play();
        }
    }
}
