using Didascalia;
using Firebase;
using Firebase.Database;
using Firebase.Extensions;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Events;

public class FirebaseClassroomManager : Singleton<FirebaseClassroomManager>
{
    public struct StartRoomResult
    {
        public string errorText;
        public bool wasSuccesful;
        public ClassSettings settings;
        public DatabaseReference database;
    }

    [Header("Firebase Configurations")]
    [Tooltip("A ID da sala atual no banco de dados")]
    [HideInInspector]
    public string ClassroomID = "";

    string _userEmail = null;
    Task<string> _userEmailTask = null;
    string _userEmailClassroomID = null;

    /// <summary>
    /// Email del usuario conectado, si ya se ha descargado (si no, null).
    /// No bloquea nunca: para esperar a tenerlo usa <see cref="GetUserEmailAsync"/>.
    ///
    /// Antes hacia GetEmailAsync(...).Result, que colgaba el juego: .Result bloquea el hilo principal
    /// esperando a la Task, pero la Task (por sus 'await') necesita volver al hilo principal para
    /// terminar -> deadlock.
    /// </summary>
    public string UserEmail => _userEmail;

    /// <summary>
    /// Devuelve el email del usuario conectado a la sala actual, descargandolo de Firebase si hace falta.
    /// Las llamadas simultaneas comparten la misma peticion.
    /// </summary>
    public Task<string> GetUserEmailAsync()
    {
        if (string.IsNullOrEmpty(ClassroomID)) return Task.FromResult<string>(null);

        if (_userEmailClassroomID != ClassroomID)
        {
            // ha cambiado la sala: el email cacheado ya no vale
            _userEmailClassroomID = ClassroomID;
            _userEmail = null;
            _userEmailTask = null;
        }

        if (_userEmail != null) return Task.FromResult(_userEmail);
        if (_userEmailTask == null) _userEmailTask = FetchFacilitatorEmailAsync(ClassroomID);
        return _userEmailTask;
    }

    private async Task<string> FetchFacilitatorEmailAsync(string classroomId)
    {
        string email = null;
        try
        {
            email = await GetEmailAsync(classroomId);
        }
        catch (Exception e)
        {
            Debug.LogError($"[Firebase] Couldn't get the user email for room {classroomId}: {e}");
        }

        if (classroomId == ClassroomID)
        {
            _userEmail = email;
            // si no se ha encontrado (o ha fallado) se permite reintentar en la siguiente llamada
            if (email == null) _userEmailTask = null;
        }
        return email;
    }


    private DatabaseReference _dbReference;
    private bool _firebaseReady = false;

    // Fila para rodar comandos do Firebase na Thread Principal
    private readonly Queue<Action> _mainThreadActions = new Queue<Action>();

    // Variáveis para guardar o pedido de sessão caso o Firebase atrase
    private bool _pendingSessionStart = false;
    private List<Student> _pendingStudents = null;

    protected override void Awake()
    {
        base.Awake();

        // Tenta carregar a ID salva localmente (fallback rápido)
        // LoadSessionID();

        FirebaseApp.CheckAndFixDependenciesAsync().ContinueWithOnMainThread(task =>
        {
            if (task.Result == DependencyStatus.Available)
            {
                _dbReference = FirebaseDatabase.DefaultInstance.RootReference;
                _firebaseReady = true;
                Debug.Log("<color=#00FF00>[Firebase]</color> Inicializado com sucesso.");

                // Se não temos a ID da sala na memória, faz a busca dinâmica no Firebase
                if (string.IsNullOrEmpty(ClassroomID))
                {
                    FetchClassroomIDFromFirebase(() =>
                    {
                        if (_pendingSessionStart)
                        {
                            StartFirebaseSession(_pendingStudents);
                        }
                    });
                }
                else if (_pendingSessionStart)
                {
                    StartFirebaseSession(_pendingStudents);
                }
            }
            else
            {
                Debug.LogError($"[Firebase] Erro de dependência: {task.Result}");
            }
        });
    }


    // 1) ID del participante de la sala/sesión
    async Task<string> GetEmailAsync(string salaId)
    {
        var db = FirebaseDatabase.DefaultInstance.RootReference;

        var pSnap = await db.Child("classroom_configs").Child(salaId)
                            .Child("facilitadorId").GetValueAsync();
        if (!pSnap.Exists) return null;
        string participantId = pSnap.Value.ToString();

        // 2) Usuario por clave directa
        var uSnap = await db.Child("usuarios").Child(participantId).GetValueAsync();
        if (uSnap.Exists && uSnap.Child("email").Exists)
            return uSnap.Child("email").Value.ToString();

        return null;
    }

/// <summary>
/// Consulta diretamente o Firebase para identificar a sala associada ao ID deste óculos.
/// Elimina a dependência estrita do PlayerPrefs.
/// </summary>
public void FetchClassroomIDFromFirebase(Action onComplete = null)
    {
        if (!_firebaseReady || _dbReference == null) return;

        string idDoOculos = SystemInfo.deviceUniqueIdentifier;

        _dbReference.Child("classroom_configs").GetValueAsync().ContinueWithOnMainThread(task =>
        {
            if (task.IsCompleted && task.Result.Exists && task.Result.ChildrenCount > 0)
            {
                DataSnapshot mostRecentRoom = null;
                string greatestDateCreated = "";

                foreach (DataSnapshot sala in task.Result.Children)
                {
                    if (sala.HasChild("activeHeadsetId") && sala.Child("activeHeadsetId").Value.ToString() == idDoOculos)
                    {
                        if (sala.HasChild("criadoEm"))
                        {
                            string dateCreated = sala.Child("criadoEm").Value.ToString();
                            if (string.Compare(dateCreated, greatestDateCreated) >= 0)
                            {
                                greatestDateCreated = dateCreated;
                                mostRecentRoom = sala;
                            }
                        }
                        else if (mostRecentRoom == null)
                        {
                            mostRecentRoom = sala;
                        }
                    }
                }

                if (mostRecentRoom != null)
                {
                    ClassroomID = mostRecentRoom.Key;

                    ListenForEventsOnCurrentClassroom();
                    _ = GetUserEmailAsync(); // se descarga ya, sin bloquear

                    Debug.Log($"<color=#00FF00>[Firebase]</color> Sala identificada via Query direta: {ClassroomID}");
                }
                else
                {
                    Debug.LogWarning($"<color=orange>[Firebase]</color> Nenhuma sala ativa encontrada para o dispositivo {idDoOculos}.");
                }
            }

            if (onComplete != null) onComplete();
        });
    }

    // Referencia en la que estamos suscritos a ChildAdded. Hay que guardarla porque cada llamada a
    // Child(...) crea un objeto nuevo, y hacer -= sobre otro objeto no quita la suscripcion.
    private DatabaseReference _commandsRef = null;
    private string _commandsClassroomID = null;

    // Claves de comandos que no hay que procesar: los que ya estaban en la base de datos al empezar
    // a escuchar (de sesiones anteriores) y los que ya se han procesado en esta sesion.
    private readonly HashSet<string> _handledCommandKeys = new HashSet<string>();

    /// <summary>
    /// Empieza a escuchar los comandos nuevos de 'comando_facilitador' de la sala actual.
    ///
    /// ChildAdded de Firebase se dispara tambien para todos los hijos que YA existen al suscribirse,
    /// asi que antes de suscribirnos leemos los comandos que hay y los marcamos como ya gestionados.
    /// Cualquier comando que llegue despues de esa lectura no estara en la lista y se procesara.
    /// </summary>
    private void ListenForEventsOnCurrentClassroom()
    {
        if (_dbReference == null || string.IsNullOrEmpty(ClassroomID)) return;

        // ya estamos escuchando esta sala: volver a suscribirse repetiria todos los comandos
        if (_commandsRef != null && _commandsClassroomID == ClassroomID) return;

        StopListeningForCommands();

        string classroomId = ClassroomID;
        DatabaseReference commandsRef = _dbReference.Child("classroom_configs").Child(classroomId).Child("comando_facilitador");
        _commandsRef = commandsRef;
        _commandsClassroomID = classroomId;
        _handledCommandKeys.Clear();

        commandsRef.GetValueAsync().ContinueWithOnMainThread(task =>
        {
            // mientras esperabamos se ha cambiado de sala o se ha dejado de escuchar
            if (_commandsRef != commandsRef) return;

            if (task.IsFaulted || task.IsCanceled)
            {
                Debug.LogWarning($"<color=orange>[Firebase]</color> Couldn't read previous commands of room {classroomId}, all of them will be processed: {task.Exception}");
            }
            else
            {
                foreach (DataSnapshot command in task.Result.Children)
                    _handledCommandKeys.Add(command.Key);
            }

            commandsRef.ChildAdded += OnCommandReceived;
            Debug.Log($"<color=#00FF00>[Firebase]</color> Listening for commands in room {classroomId} ({_handledCommandKeys.Count} previous commands ignored).");
        });
    }

    private void StopListeningForCommands()
    {
        if (_commandsRef != null) _commandsRef.ChildAdded -= OnCommandReceived;
        _commandsRef = null;
        _commandsClassroomID = null;
    }

    private void Update()
    {
        while (_mainThreadActions.Count > 0)
        {
            _mainThreadActions.Dequeue()?.Invoke();
        }
    }

    public void StartFirebaseSession(List<Student> students)
    {
        // Se a conexão ou a ID da sala ainda não estiverem prontas, realiza a busca assíncrona
        if (!_firebaseReady || _dbReference == null || string.IsNullOrEmpty(ClassroomID))
        {
            _pendingSessionStart = true;
            _pendingStudents = students;
            Debug.Log("<color=#FFFF00>[Firebase]</color> Aguardando conexão/identificação da sala para enviar os dados...");

            if (_firebaseReady && string.IsNullOrEmpty(ClassroomID))
            {
                FetchClassroomIDFromFirebase(() =>
                {
                    if (_pendingSessionStart && !string.IsNullOrEmpty(ClassroomID))
                    {
                        StartFirebaseSession(_pendingStudents);
                    }
                });
            }
            return;
        }

        _pendingSessionStart = false;
        DatabaseReference roomRef = _dbReference.Child("classroom_configs").Child(ClassroomID);

        roomRef.Child("situacao_atual").Child("ativo").SetValueAsync("sim");

        Dictionary<string, object> alunosDict = new Dictionary<string, object>();
        for (int i = 0; i < students.Count; i++)
        {
            Student student = students[i];
            string condition = "Típico"; // Default

            if (student.StType == StudentType.ADHD)
            {
                condition = "ADHD";
            }
            else if (student.StType == StudentType.Autistic)
            {
                condition = "TEA";
            }

            Dictionary<string, string> studentData = new Dictionary<string, string>();
            studentData["nome"] = student.Name;
            studentData["condicao"] = condition;

            alunosDict["Aluno" + (i + 1)] = studentData;
        }
        roomRef.Child("Alunos").SetValueAsync(alunosDict);

        Debug.Log("<color=#00FFFF>[Firebase]</color> Sessão iniciada, Alunos enviados e escutando comandos.");
    }

    public void EndFirebaseSession()
    {
        if (!_firebaseReady || _dbReference == null || string.IsNullOrEmpty(ClassroomID)) return;

        DatabaseReference roomRef = _dbReference.Child("classroom_configs").Child(ClassroomID);

        roomRef.Child("situacao_atual").Child("ativo").SetValueAsync("nao");
        StopListeningForCommands();
        roomRef.Child("comando_facilitador").RemoveValueAsync();

        Debug.Log("<color=#FF0000>[Firebase]</color> Sessão encerrada e dados limpos.");
    }

    public void StartRoom(UnityAction<StartRoomResult> action)
    {
        if (!_firebaseReady || _dbReference == null)
        {
            // Firebase todavia no esta listo: esperamos a que lo este y reintentamos,
            // en vez de seguir con _dbReference a null.
            FirebaseApp.CheckAndFixDependenciesAsync().ContinueWithOnMainThread(task =>
            {
                if (!task.IsFaulted && task.Result == DependencyStatus.Available)
                {
                    _dbReference = FirebaseDatabase.DefaultInstance.RootReference;
                    _firebaseReady = true;
                    Debug.Log("<color=#00FF00>[Firebase]</color> Initialized successfully.");

                    if (_pendingSessionStart)
                    {
                        StartFirebaseSession(_pendingStudents);
                    }

                    StartRoom(action); // volvemos a llamar a esto cuando tengamos firebase iniciado y  así continúa la ejecución
                }
                else
                {
                    Debug.LogError("[Firebase] Dependency error while starting the room.");

                    StartRoomResult failed = new StartRoomResult();
                    failed.wasSuccesful = false;
                    failed.settings = null;
                    failed.database = null;
                    failed.errorText = "Firebase indisponivel.";
                    action.Invoke(failed);
                }
            });
            return;
        }


        StartRoomResult result;
        result.wasSuccesful = false;
        result.settings = null;
        result.errorText = string.Empty;
        result.database = null;

        if (ClassroomID == null || ClassroomID == string.Empty)
        {
            _dbReference.Child("classroom_configs")
               .GetValueAsync().ContinueWithOnMainThread(task =>
               {
                   if (task.IsFaulted)
                   {
                       Debug.LogError("<color=red>[MENU]</color> Falha ao buscar no Firebase.");
                       result.errorText = "Erro de conexão com o servidor.";
                       action.Invoke(result);
                   }
                   else if (task.IsCompleted)
                   {
                       DataSnapshot snapshot = task.Result;
                       if (snapshot.Exists && snapshot.ChildrenCount > 0)
                       {
                           DataSnapshot mostRecentRoom = null;
                           string greatestDateCreated = "";
                           int foundRooms = 0;

                           foreach (DataSnapshot sala in snapshot.Children)
                           {
                               if (sala.HasChild("activeHeadsetId") && sala.Child("activeHeadsetId").Value.ToString() == SystemInfo.deviceUniqueIdentifier)
                               {
                                   foundRooms++;

                                   if (sala.HasChild("criadoEm"))
                                   {
                                       string dateCreated = sala.Child("criadoEm").Value.ToString();
                                       if (string.Compare(dateCreated, greatestDateCreated) >= 0)
                                       {
                                           greatestDateCreated = dateCreated;
                                           mostRecentRoom = sala;
                                       }
                                   }
                                   else
                                   {
                                       if (mostRecentRoom == null) mostRecentRoom = sala;
                                   }
                               }
                           }

                           if (mostRecentRoom != null)
                           {
                               Debug.Log($"<color=#00FF00>[MENU]</color> Sucesso! {foundRooms} sala(s) encontrada(s) para este óculos. Injetando dados da sala: {mostRecentRoom.Child("roomName").Value}");

                               ClassroomID = mostRecentRoom.Key; // Atualiza a variável na memória imediatamente!
                               ListenForEventsOnCurrentClassroom();
                               _ = GetUserEmailAsync(); // se descarga ya, sin bloquear

                               result.settings = ReadClassSettings(mostRecentRoom);
                               result.wasSuccesful = true;
                               result.errorText = string.Empty;
                               result.database = _dbReference.Child("classroom_configs").Child(ClassroomID);
                           }
                           else
                               result.errorText = "Nenhuma aula agendada para este dispositivo no momento.";
                       }
                       else
                           result.errorText = "Banco de dados vazio.";

                       action.Invoke(result);
                   }
               });
        }
        else
        {
            _dbReference.Child("classroom_configs").Child(ClassroomID).GetValueAsync().ContinueWithOnMainThread(task =>
            {
                if (task.IsFaulted)
                {
                    Debug.LogError($"Couldn't find {ClassroomID} room. Try using pressing the Enter button");
                    ClassroomID = null;
                    result.errorText = "Nao foi possivel ler a sala.";
                    action.Invoke(result);
                }
                else if (task.IsCompleted) 
                {
                    DataSnapshot roomSnapshot = task.Result;

                    if (!roomSnapshot.Exists)
                    {
                        Debug.LogError($"Room {ClassroomID} does not exist anymore.");
                        ClassroomID = null; // la proxima vez se vuelve a buscar la sala de este dispositivo
                        result.errorText = "Sala nao encontrada.";
                        action.Invoke(result);
                        return;
                    }

                    try
                    {
                        result.settings = ReadClassSettings(roomSnapshot);
                    }
                    catch (Exception e)
                    {
                        Debug.LogError($"Room {ClassroomID} has an incomplete configuration: {e}");
                        result.errorText = "Configuracao da sala incompleta.";
                        action.Invoke(result);
                        return;
                    }

                    // tras un EndRoom dejamos de escuchar; es idempotente si ya estamos escuchando esta sala
                    ListenForEventsOnCurrentClassroom();
                    result.wasSuccesful = true;
                    result.errorText = string.Empty;
                    result.database = _dbReference.Child("classroom_configs").Child(ClassroomID);


                    action.Invoke(result);
                }
            });
        }

    }

    public void SetStreamingPin(string pin)
    {
        DatabaseReference roomRef = _dbReference.Child("classroom_configs").Child(ClassroomID);
        roomRef.Child("pinStreaming").SetValueAsync(pin);
    }

    private ClassSettings ReadClassSettings(DataSnapshot room)
    {
        ClassSettings classSettings = new ClassSettings();

        classSettings.NumBoys = ParseInt("numBoys", room);
        classSettings.NumGirls = ParseInt("numGirls", room);
        classSettings.NumDesks = ParseInt("numDesks", room);
        classSettings.ClassShape = (ClassSettings.Shape)ParseInt("shape", room);
        classSettings.Rows = ParseInt("rows", room);
        classSettings.Cols = ParseInt("cols", room);
        classSettings.Radius = ParseInt("radius", room);
        classSettings.MaxDesksInSemiCircle = ParseInt("maxDesksInSemiCircle", room);
        classSettings.StudentPositions = ParseIntArray("posicao_alunos", room);
        
        if (room.HasChild("numTEA"))
            classSettings.NumTEA = ParseInt("numTEA", room);

        if (room.HasChild("numADHD"))
            classSettings.NumADHD = ParseInt("numADHD", room);

        return classSettings;
    }

    private int ParseInt(string name, DataSnapshot parent)
    {
        return int.Parse(parent.Child(name).Value.ToString());
    }

    private int[] ParseIntArray(string name, DataSnapshot parent)
    {
        return parent.Child(name).Children
        .Select(child => int.Parse(child.Value.ToString()))
        .ToArray();
    }

    private void OnCommandReceived(object sender, ChildChangedEventArgs args)
    {
        if (args.DatabaseError != null) return;

        DataSnapshot snapshot = args.Snapshot;

        // comando anterior a la sesion o ya procesado
        if (!_handledCommandKeys.Add(snapshot.Key)) return;

        if (snapshot.HasChild("tipo_conflito"))
        {
            string tipoConflitoWeb = snapshot.Child("tipo_conflito").Value.ToString();

            string alunoAlvo = "";
            if (snapshot.HasChild("aluno_alvo")) alunoAlvo = snapshot.Child("aluno_alvo").Value.ToString();

            string message = "";
            if (snapshot.HasChild("mensagem")) message = snapshot.Child("mensagem").Value.ToString();
            else if (snapshot.HasChild("som")) message = snapshot.Child("som").Value.ToString();

            _mainThreadActions.Enqueue(() => ProcessFirebaseCommand(alunoAlvo, tipoConflitoWeb, message));
        }
    }

    private void ProcessFirebaseCommand(string alunoAlvo, string tipoConflitoWeb, string message = "")
    {
        Debug.Log($"<color=#FFA500>[Firebase Comando]</color> Alvo: {alunoAlvo} | Ação recebida: {tipoConflitoWeb}");

        EventData eventData = new EventData(message, tipoConflitoWeb, (new List<string>() { alunoAlvo }));

        GameDataManager.Instance.SendData(eventData);

        if (tipoConflitoWeb == "TakeMaterialAll")
        {
            StudentManager.Instance.GetMaterialOutAllStudents();
            return;
        }
        if (tipoConflitoWeb == "ResetAllStudents")
        {
            StudentManager.Instance.ResetAllStudents();
            return;
        }
        if (tipoConflitoWeb == "ResetSingleStudent")
        {
            StudentManager.Instance.GetStudentByName(alunoAlvo).Behaviour.ResetToIdleState();
        }
        if (tipoConflitoWeb == "TextToSpeech")
        {
            Student st = StudentManager.Instance.GetStudent(alunoAlvo);
            st.Speak(message);
            return;
        }
        if (tipoConflitoWeb == "StartRoom")
        {
            StartRoom(ClassManager.Instance.StartFirebaseClass);
            return;
        }
        if (tipoConflitoWeb == "EndRoom")
        {
            SceneChanger.ChangeScene("newMenu", () => { 
                ClassManager.Instance.DestroyClass(); 
                WebDashboardManager.ResetConnection(); });
            FirebaseClassroomManager.Instance.EndFirebaseSession();
            return;
        }
        if (tipoConflitoWeb == "PlaySound")
        {
            if (ClassSFXManager.Exists)
            {
                // message = 'som'
                ClassSFXManager.Instance.PlaySound(message);
            }
        }

        Student alvo = StudentManager.Instance.GetStudent(alunoAlvo);

        if (alvo == null)
        {
            Debug.LogWarning($"<color=red>[Firebase]</color> Aluno alvo '{alunoAlvo}' não encontrado. O comando {tipoConflitoWeb} foi ignorado.");
            return;
        }

        if (tipoConflitoWeb == "Make Students Laugh") { StudentManager.Instance.MakeNearbyStudentsLaugh(alvo); return; }
        if (tipoConflitoWeb == "Make Students Talk") { StudentManager.Instance.MakeNearbyStudentsTalk(alvo); return; }

        ConflictType type = ConflictType.UNKNOWN;

        switch (tipoConflitoWeb)
        {
            case "HyperstimulationConflict": type = ConflictType.Hyperstimulation; break;
            case "GetDistractedTEAConflict": type = ConflictType.DistractionTEA; break;
            case "BotherSomeoneConflict": type = ConflictType.BotherStudents; break;
            case "GetMaterialWrongConflict": type = ConflictType.MaterialOutWrong; break;
            case "DrawDistractedConflict": type = ConflictType.DrawDistracted; break;
            case "StandUpConflict": type = ConflictType.StandUp; break;

            case "SitTogether":
                type = ConflictType.SitTogether;
                break;

            case "StandUp":
                break;
            case "LeaveDesk":
                break;
            case "GoToFloor":
                break;
            case "MoveToRandomPoint":
                break;
            case "RunToRandomPoint":
                break;
            case "AnxiousRunToRandomPoint":
                break;
            case "MoveToFrontDoor":
                break;
            case "ChangeSits":
                break;

            case "TakeMaterialAll":
                break;
            case "TakeMaterialOut":
                break;
            case "Make Students Laugh":
                break;
            case "Make Students Talk":
                break;
            case "ResetAllStudents":
                StudentManager.Instance.ResetAllStudents();
                return;

            case "ResetSingleStudent":
                StudentManager.Instance.ResetSingleStudent(alunoAlvo);
                return;

            default:
                Debug.LogWarning($"[Firebase] O comando '{tipoConflitoWeb}' foi ignorado por ser uma ação avulsa ou não mapeada.");
                return;
        }

        StudentManager.Instance.GenerateConflictForSpecificStudent(alunoAlvo, type);
    }

    public void SendJsonData(string data, int num)
    {
        if (string.IsNullOrEmpty(WebDashboardManager.Instance.SessionID)) return;

        _dbReference.Child("data").
            Child(WebDashboardManager.Instance.SessionID).
            Child($"{WebDashboardManager.Instance.SessionID.ToString()}_{num.ToString()}")
            .SetRawJsonValueAsync(data).ContinueWithOnMainThread(task => {
            if (task.IsFaulted)
            {
                Debug.LogError("Failed to write JSON: " + task.Exception);
            }
            else if (task.IsCompleted)
            {
                Debug.Log("JSON añadido con éxito al historial!");
            }
        });
    }

    private void OnDestroy()
    {
        EndFirebaseSession();
    }
}