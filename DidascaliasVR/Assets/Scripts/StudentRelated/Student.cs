using System.Collections.Generic;
using TMPro;
using UnityEditor;
using UnityEngine;
using UnityEngine.AI;
using Didascalia;
using System.Threading.Tasks;

/// <summary>
/// Chico (0) o Chica (1) (de momento)
/// </summary>
public enum Gender { Boy, Girl };

public enum StudentType
{
    Participative_NonProblematic,
    NonParticipative_NonProblematic,
    Talkative,
    Problematic,

    ADHD,
    Autistic
}

/// <summary>
/// Componente que representa a una estudiante
/// </summary>
public class Student : MonoBehaviour
{
    [SerializeField,
        Tooltip("Texto que muestra el nombre del estudiante al jugador")]
    TextMeshProUGUI _nameTag;

#if UNITY_EDITOR
    [Header("Debug")]
    [SerializeField]
    private TextMeshProUGUI _debugTypeText = null;
#endif

    [HideInInspector]
    public AudioSource _audioSource = null;

    [Header("Deteccion de voz (mover la boca)")]
    [SerializeField, Tooltip("Nivel RMS por encima del cual se considera que hay voz")]
    private float _voiceStartThreshold = 0.01f;
    [SerializeField, Tooltip("Nivel RMS por debajo del cual se considera silencio (menor que el de inicio)")]
    private float _voiceStopThreshold = 0.005f;
    [SerializeField, Tooltip("Segundos de silencio continuo antes de dejar de mover la boca")]
    private float _silenceGraceTime = 0.15f;

    private const int VoiceSamples = 256;
    private float[] _voiceBuffer = new float[VoiceSamples];
    private bool _isMouthMoving = false;
    private float _silenceTimer = 0f;

    static Student _talkingStudent = null;

    /// <summary>
    /// Estudiante que est� justo antes de nuestro estudiante
    /// Puede tomar valor 'null' si es el primero
    /// </summary>
    [HideInInspector] public Student PreviousStudent = null;
    /// <summary>
    /// Estudiante que est� justo despu�s de nuestro estudiante
    /// Puede tomar valor 'null' si es el �ltimo
    /// </summary>
    [HideInInspector] public Student NextStudent = null;

    private string _context = null;
    private string _ctxStateName = null;
    private string _ctxStateDescription = null;

    private List<string> _interactionHistory = null;

    NavMeshAgent _agent;

    [SerializeField]
    StudentType _type = StudentType.NonParticipative_NonProblematic;

    public StudentType StType
    {
        get { return _type; }
        set
        {
            SetStudentType(value);
        }
    }

    public void SetStudentType(StudentType type)
    {
        _type = type;
        this.Behaviour.SetBehaviourPattern(StudentManager.Instance.GetBehaviourModifier(_type));
#if UNITY_EDITOR
        UpdateNameTag();
#endif
    }

    private void UpdateNameTag()
    {
#if UNITY_EDITOR
        _nameTag.text = _name.ToUpper();
        _debugTypeText.text = StType.ToString();
#else
        _nameTag.text = _name.ToUpper();
#endif

    }

    string _name;

    /// <summary>
    /// Nombre del estudiante.
    /// Deber�a ser �nico entre los dem�s estudiantes.
    /// Ser� el identificador de cada estudiante, lo usaremos
    /// tambi�n para refererinos a ellos mediante voz.
    /// </summary>
    public string Name { get { return _name; } 
        set 
        { 
            _name = value;
            UpdateNameTag();
        } 
    }

    private int _age;

    /// <summary>
    /// Nombre del estudiante.
    /// Deber�a ser �nico entre los dem�s estudiantes.
    /// Ser� el identificador de cada estudiante, lo usaremos
    /// tambi�n para refererinos a ellos mediante voz.
    /// </summary>
    public int Age
    {
        get { return _age; }
        set
        {
            _age = value;
        }
    }

    private AzureTTSVoiceConfig.VoiceParameters _voice;

    /// <summary>
    /// Voz del estudiante para Azure
    /// </summary>
    public AzureTTSVoiceConfig.VoiceParameters Voice
    {
        get { return _voice; }
        set
        {
            _voice = value;
        }
    }


    private Conflict _activeConflict = null;
    public Conflict ActiveConflict => _activeConflict;

    private Coroutine _currentConflictRun = null;

    public void SetConflict(Conflict conflict) => _activeConflict = conflict;
    public void RunConflict()
    {
        if (_activeConflict == null)
            Debug.LogError($"Can't run a conflict because '{Name}' doesn't have an active conflict assigned.");
        else if (_currentConflictRun != null) 
            Debug.LogError($"Can't run a conflict because '{Name}' has already an instance running.");
        else
        {
            // _nameTag.color = Color.red;
            _currentConflictRun = StartCoroutine(_activeConflict.Run());
        }
    }

    public void StopConflict()
    {
        if (_activeConflict == null) 
            Debug.LogError($"Can't stop a conflict because '{Name}' doesn't have an active conflict assigned.");
        
        if (_currentConflictRun != null)
        {
            StopCoroutine(_currentConflictRun);
            _currentConflictRun = null;
            _nameTag.color = Color.white;
        }
    }

    private StudentBehaviour _behaviour = null;
    public StudentBehaviour Behaviour { get {
            if (_behaviour == null) _behaviour = GetComponent<StudentBehaviour>();
            return _behaviour; } }

    private Desk _desk = null;
    private Desk _originalDesk = null;

    /// <summary>
    /// El escritorio al que el alumno está vinculado
    /// </summary>
    public Desk Desk { get { return _desk; }
        set { _desk = value; } }

    /// <summary>
    /// El escritorio al que el alumno está vinculado que representa el sitio que el 
    /// profesor le asignó. Esta variable SÓLO cambiará cuando sea la docente
    /// la que exija el cambio de escritorio de los alumnos y no sucederá
    /// el cambio cuando sea el alumno el que decida cambiarse de sitio
    /// </summary>
    public Desk OriginalDesk
    {
        get { return _originalDesk; }
        set { _originalDesk = value; }
    }

    [Header("Parameters")]
    [SerializeField, Tooltip("Student's gender")]
    private Gender _gender;
    /// <summary>
    /// G�nero del estudiante.
    /// </summary>
    public Gender Gender
    {
        get { return _gender; }
    }

    public void SetGender(Gender gender) => _gender = gender;

    public void Select()
    {
        if(_nameTag.color == Color.white) _nameTag.color = Color.blue;
    }

    public void ResetColor()
    {
        _nameTag.color = Color.white;
    }

    public void ChangeColorOnSpeak()
    {
        if (_talkingStudent != null) _talkingStudent.ResetColor();

        _nameTag.color = Color.yellow;
        
        _talkingStudent = this;
    }

    public async void Speak(string speak)
    {
        Didascalia.Utils.Log.Message(Name + " speaks: " + speak, this);

        if (AzureTextToSpeech.Instance != null && _audioSource != null)
        {
            ChangeColorOnSpeak();
            Task<AudioClip> task = AzureTextToSpeech.Instance.SynthetizeSpeech(speak, Voice);
            await task;

            AudioClip clip = task.Result;
            if (clip != null)
            {
                _isMouthMoving = false;
                _silenceTimer = 0f;
                _audioSource.clip = clip;
                _audioSource.Play();
            }
            else
            {
                Debug.LogError("Error while trying to syntethize speech for student " + Name);
                return;
            }
        }
        else
            return;

        // Comprobar si el AudioSource está reproduciendo voz real
        if (_audioSource != null && _audioSource.isPlaying)
        {
            // El alumno empieza a hablar (emitir sonido)
            if (ConversationalFlowAnalyzer.Instance != null)
            {
                ConversationalFlowAnalyzer.Instance.OnSpeakerStarted(Name, speak);
            }

            try
            {
                // Esperamos frame a frame mientras el AudioSource siga sonando
                // (Comprobamos this != null por si se cambia de escena a mitad de frase)
                while (this != null && _audioSource != null && _audioSource.isPlaying)
                {
                    UpdateMouthFromAudio();
                    await Task.Yield();
                }
            }
            finally
            {
                // El alumno termina de hablar (emitir sonido)
                if (ConversationalFlowAnalyzer.Instance != null)
                {
                    ConversationalFlowAnalyzer.Instance.OnSpeakerEnded(Name);
                }
            }
        }

        _isMouthMoving = false;
        Behaviour.StopTalking();
        ResetColor();
    }

    /// <summary>
    /// Nivel RMS de lo que esta sonando ahora mismo por el AudioSource.
    /// </summary>
    private float GetCurrentAudioLevel()
    {
        _audioSource.GetOutputData(_voiceBuffer, 0);

        float sum = 0f;
        for (int i = 0; i < _voiceBuffer.Length; i++)
            sum += _voiceBuffer[i] * _voiceBuffer[i];

        return Mathf.Sqrt(sum / _voiceBuffer.Length);
    }

    /// <summary>
    /// Llama a StartTalking/StopTalking segun haya o no audio en el clip actual.
    /// Usa histeresis y un tiempo de gracia para no cerrar la boca en pausas cortas.
    /// </summary>
    private void UpdateMouthFromAudio()
    {
        float level = GetCurrentAudioLevel();

        if (!_isMouthMoving)
        {
            if (level > _voiceStartThreshold)
            {
                _isMouthMoving = true;
                _silenceTimer = 0f;
                Behaviour.StartTalking();
            }
        }
        else if (level < _voiceStopThreshold)
        {
            _silenceTimer += Time.deltaTime;
            if (_silenceTimer >= _silenceGraceTime)
            {
                _isMouthMoving = false;
                Behaviour.StopTalking();
            }
        }
        else
        {
            _silenceTimer = 0f;
        }
    }

    public void SetContext(string newContext)
    {
        _context = newContext;
    }

    public void SetStateContext(string stateName, string stateDescription)
    {
        _ctxStateName = stateName;
        _ctxStateDescription = stateDescription;
    }

    public string GetContext()
    {
        return LLMManager.Instance.AddHistoryToContext(_context, _interactionHistory);
    }

    public void AddStudentInteractionContext(string interactionContext)
    {
        if (_interactionHistory == null) _interactionHistory = new List<string>();
        _interactionHistory.Add(Name + ": " + interactionContext);
    }

    public void AddTeacherInteractionContext(string interactionContext)
    {
        if (_interactionHistory == null) _interactionHistory = new List<string>();
        _interactionHistory.Add("Profesor: " + interactionContext);
    }

    private void Start()
    {
        if(!_nameTag)
        {
            _nameTag = GetComponentInChildren<TextMeshProUGUI>();
            if (!_nameTag) Debug.LogError("No name tag found in student");
        }

        // el nombre sigue la cabeza y sube cuanto más lejos está el estudiante del jugador.
        // Normalmente el prefab base ya trae el componente configurado; esto es solo una red de seguridad
        if (_nameTag && !TryGetComponent<NameTagFollow>(out _))
            gameObject.AddComponent<NameTagFollow>();

        _agent = GetComponent<NavMeshAgent>();

        _audioSource = GetComponent<AudioSource>();
    }
}

#if UNITY_EDITOR
[CustomEditor(typeof(Student))]
public class StudentEditor : Editor
{
    private string say = "";

    public override void OnInspectorGUI()
    {
        EditorGUILayout.Space(10);
        EditorGUILayout.LabelField("Speech", EditorStyles.boldLabel);

        say = EditorGUILayout.TextField("Say", say);

        if (GUILayout.Button("Speak"))
        {
            Student miTarget = (Student)target;

            miTarget.Speak(say);
        }

        DrawDefaultInspector();

    }
}
#endif