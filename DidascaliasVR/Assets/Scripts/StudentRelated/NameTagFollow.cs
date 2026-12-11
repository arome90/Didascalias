using TMPro;
using Unity.XR.CoreUtils;
using UnityEngine;

/// <summary>
/// Coloca la etiqueta con el nombre del estudiante encima de su cabeza.
///
/// La NameTag vive en el prefab base de Student, fuera del esqueleto del modelo, para que
/// todas las variantes la hereden aunque cambien el modelo. Por eso no cuelga de ningún hueso:
/// este componente la mueve cada frame hasta el hueso indicado (+ un offset).
///
/// Además, cuanto más lejos está el estudiante del jugador (XROrigin), más alto se coloca
/// el nombre, para que no lo tapen los estudiantes que están más cerca.
/// </summary>
public class NameTagFollow : MonoBehaviour
{
    [SerializeField,
        Tooltip("Transform que se desplaza. Si se deja vacío se usa el objeto hijo llamado 'NameTag' " +
                "o, si no existe, el Canvas que contiene el nombre del estudiante")]
    Transform _nameTagRoot;

    [Header("Seguimiento de la cabeza")]
    [SerializeField,
        Tooltip("Nombre del hueso del modelo que sigue el nombre. Cada variante puede sobrescribirlo " +
                "porque cada modelo tiene su propio esqueleto. Si no se encuentra, se usa el hueso " +
                "Head del Avatar humanoide")]
    string _followBoneName = "";
    [SerializeField,
        Tooltip("Desplazamiento desde el hueso, en el espacio local de la raíz del estudiante " +
                "(Y = hacia arriba, Z = hacia delante del estudiante)")]
    Vector3 _boneOffset = new Vector3(0.0f, 0.45f, 0.0f);

    [Header("Altura según distancia al jugador (metros, en el plano horizontal)")]
    [SerializeField, Tooltip("A esta distancia o menos, no se añade altura extra")]
    float _minDistance = 1.5f;
    [SerializeField, Tooltip("A esta distancia o más, se añade la altura extra máxima")]
    float _maxDistance = 8.0f;
    [SerializeField, Tooltip("Altura extra (metros) que se añade al nombre a la distancia máxima")]
    float _maxExtraHeight = 0.6f;
    [SerializeField, Tooltip("Curva que reparte la altura entre la distancia mínima y la máxima (0..1 en ambos ejes)")]
    AnimationCurve _heightCurve = AnimationCurve.Linear(0.0f, 0.0f, 1.0f, 1.0f);
    [SerializeField, Tooltip("Velocidad con la que el nombre se mueve hasta su nueva altura extra. 0 = inmediato")]
    float _smoothSpeed = 5.0f;

    static XROrigin _xrOrigin;

    Transform _followBone;
    Vector3 _baseLocalPosition;
    float _currentExtraHeight;

    public Transform NameTagRoot => _nameTagRoot;

    private void Start()
    {
        if (!_nameTagRoot) _nameTagRoot = FindNameTagRoot(transform);

        if (!_nameTagRoot)
        {
            Debug.LogWarning($"{name}: no name tag found, NameTagFollow disabled", this);
            enabled = false;
            return;
        }

        _baseLocalPosition = _nameTagRoot.localPosition;
        _followBone = FindFollowBone();

        if (!_followBone)
            Debug.LogWarning($"{name}: bone '{_followBoneName}' not found, the name tag will stay at its prefab position", this);
    }

    private void LateUpdate()
    {
        Vector3 basePosition;
        if (_followBone)
        {
            basePosition = _followBone.position + transform.rotation * _boneOffset;
        }
        else
        {
            Transform parent = _nameTagRoot.parent;
            basePosition = parent ? parent.TransformPoint(_baseLocalPosition) : _baseLocalPosition;
        }

        _currentExtraHeight = ComputeExtraHeight(basePosition);
        _nameTagRoot.position = basePosition + Vector3.up * _currentExtraHeight;
    }

    float ComputeExtraHeight(Vector3 nameTagPosition)
    {
        Transform player = GetPlayerTransform();
        if (!player) return _currentExtraHeight;

        Vector3 toPlayer = player.position - nameTagPosition;
        toPlayer.y = 0.0f;

        float t = Mathf.InverseLerp(_minDistance, _maxDistance, toPlayer.magnitude);
        float target = _heightCurve.Evaluate(t) * _maxExtraHeight;

        if (_smoothSpeed <= 0.0f) return target;
        return Mathf.Lerp(_currentExtraHeight, target, 1.0f - Mathf.Exp(-_smoothSpeed * Time.deltaTime));
    }

    Transform FindFollowBone()
    {
        if (!string.IsNullOrEmpty(_followBoneName))
        {
            Transform bone = FindDeepChild(transform, _followBoneName);
            if (bone) return bone;
        }

        foreach (Animator animator in GetComponentsInChildren<Animator>(true))
        {
            if (animator.avatar && animator.avatar.isHuman)
            {
                Transform head = animator.GetBoneTransform(HumanBodyBones.Head);
                if (head) return head;
            }
        }
        return null;
    }

    /// <summary>
    /// Busca la NameTag: primero un hijo llamado "NameTag" y si no, el Canvas del primer texto TMP
    /// </summary>
    public static Transform FindNameTagRoot(Transform root)
    {
        Transform nameTag = FindDeepChild(root, "NameTag");
        if (nameTag) return nameTag;

        TextMeshProUGUI text = root.GetComponentInChildren<TextMeshProUGUI>(true);
        if (!text) return null;
        return text.canvas ? text.canvas.transform : text.transform;
    }

    public static Transform FindDeepChild(Transform parent, string childName)
    {
        foreach (Transform child in parent)
        {
            if (child.name == childName) return child;
            Transform found = FindDeepChild(child, childName);
            if (found) return found;
        }
        return null;
    }

    /// <summary>
    /// Devuelve la cabeza del jugador (cámara del XROrigin) o, si no hay cámara, el propio XROrigin
    /// </summary>
    static Transform GetPlayerTransform()
    {
        if (!_xrOrigin) _xrOrigin = FindFirstObjectByType<XROrigin>();
        if (!_xrOrigin) return null;

        return _xrOrigin.Camera ? _xrOrigin.Camera.transform : _xrOrigin.transform;
    }
}
