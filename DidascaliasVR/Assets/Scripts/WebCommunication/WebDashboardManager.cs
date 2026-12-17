using Didascalia;
using Newtonsoft.Json;
using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.Networking;
using WebSocketSharp;

// -------------------------
// *************************
//        DISCLAIMER
//        DISCLAIMER
// *************************
// -------------------------

// A ver, aquí hay mil cosas que están extremadamente feas en general.
// Todas estas estructuras de aquí no tendrían que tener los nombres
// que tiene o directamente ni deberían existir.
// La web está hecha para que funcione como funcionaba antes,
// así que hasta que no consigamos acceso para modificarla a nuestro gusto y cambiar
// los parámetros que se reciben y tal, no podemos hacer mucho.
// De momento, muchas de estas clases deben quedar así por mucho que pese.

// Un saludo

[Serializable]
// Decide qué botones queremos crear en la web
public struct WebOptions
{
    public string[] opcionesGlobales; // no cambiar nombre
}

[Serializable]
// Un Vector2 serializable, que cualquiera pensaría que ya se podría pero no lolazo
public struct VectorJson
{
    public float x;
    public float y;

    /// <summary>
    /// Constructor para un vector en formato JSON.
    /// </summary>
    /// <param name="xValue">El valor en X</param>
    /// <param name="yValue">El valor en Y</param>
    public VectorJson(float xValue, float yValue)
    {
        x = xValue;
        y = yValue;
    }
}

[Serializable]
// Mensaje enviado al iniciar la clase, que sirve para
// colocar a los alumnos en la web y añadir el catálogo de botones
public struct InitialMessageData
{
    public WebStudent[] alumnosPosiciones; // no cambiar nombre
    //public string horaClase;
    //public long tiempoSesion;
    public WebOptions catalogo; // no cambiar nombre
    public string deviceID;

    /// <summary>
    /// Constructor para el mensaje inicial con los datos de los alumnos y el cat logo de opciones.
    /// </summary>
    /// <param name="students">Alumnos represntados para formato web</param>
    /// <param name="cat">El cat logo de opciones disponibles</param>
    public InitialMessageData(WebStudent[] students, WebOptions options)
    {
        //horaClase = hora;
        //tiempoSesion = sesion;
        this.alumnosPosiciones = students;
        this.catalogo = options;
        deviceID = WebDashboardManager.Instance.ClientID;
    }
}

[Serializable]
// Estudiante representado en la web
public struct WebStudent
{
    public string nombre; // no cambiar nombre
    public int id; // no sirve para nada (?
    public VectorJson posicion; // no cambiar nombre
}

/// <summary>
/// Esto es para los eventos que se llaman
/// al pulsar los botones en web
/// </summary>
public enum WebEventType
{
    // special
    Message = -1,

    // original
    Disrespect = 0,
    SitTogether,
    StandUp,

    // tea
    Hyperstimulation,
    Frustration,

    // tdah
    Disorganization,
    Impulsivity,
    Inattention,


    // ...
    Restart
}

[Serializable]
// Mensaje recibido
public struct ReceivedWebMessage
{
    public string type;
    public WebEventType id;
    public string data;
    public string studentName;
}

// Tipo de mensaje a enviar
public enum SentWebMessageType
{
    NewSpectator = 0,
    CreateSession = 1,
    Init = 2,
    Info = 3,
    Action = 4,
    Resume = 5,
    JsonData = 6
}

[Serializable]
// Mensaje para mandar a la web
// Contiene su tipo, la sesión a la que pertenece,
// los datos a enviar y el identificador de dispositivo
public struct WebMessage
{
    public int type; // no cambiar nombre
    public string session; // no cambiar nombre
    public object data; // no cambiar nombre
    public string deviceID; // no cambiar nombre

    /// <summary>
    /// Constructor para enviar un mensaje con tipo, sesi n y datos.
    /// </summary>
    /// <param name="messageType">El tipo de mensaje</param>
    /// <param name="sessionId">El ID de la sesi n</param>
    /// <param name="dat">Los datos del mensaje</param>
    public WebMessage(SentWebMessageType messageType, string sessionId, object dat)
    {
        session = sessionId;
        type = (int)messageType;
        data = dat;
        deviceID = WebDashboardManager.Instance.ClientID;
    }
}

[Serializable]
// Mensaje para sincronizar con Firebase
// Contiene su tipo, la sesión a la que pertenece,
// los datos a enviar y el identificador de dispositivo
public struct FirebaseSyncMessage
{
    public struct FirebaseSyncMessageData
    {
        public string deviceID;
        public string email;
        public string salaID;
    }
    
    public int type; // no cambiar nombre
    public string session; // no cambiar nombre
    public FirebaseSyncMessageData data; // no cambiar nombre

    /// <summary>
    /// Constructor para enviar un mensaje con tipo, sesi n y datos.
    /// </summary>
    /// <param name="messageType">El tipo de mensaje</param>
    /// <param name="sessionId">El ID de la sesi n</param>
    /// <param name="dat">Los datos del mensaje</param>
    public FirebaseSyncMessage(string sessionId, string mail, string roomID)
    {
        session = sessionId;
        type = (int)SentWebMessageType.Init;
        data = new FirebaseSyncMessageData();
        data.deviceID = WebDashboardManager.Instance.ClientID;
        data.email = mail;
        data.salaID = roomID;
    }
}

/// <summary>
/// Realiza la conexión con la web mediante un WebSocket. Se encargará de mandar
/// y recibir todos los mensajes necesarios. Cualquier mensaje a ser enviado
/// debe pasar por esta clase.
/// </summary>
public class WebDashboardManager : Singleton<WebDashboardManager>
{
    const uint WebEventTypeConflictCount = 9;

    [SerializeField]
    string _initialBaseUrl = "cyclops-dev.uab.cat";

    string _currentUrl;

    WebSocket _socket = null;

    /// <summary>
    /// ID del cliente. Se representa como la DeviceUniqueIdentifier
    /// </summary>
    private string _clientID;
    /// <summary>
    /// ID del cliente.
    /// </summary>
    public string ClientID { get { return _clientID; } }

    /// <summary>
    /// Si se ha establecido o no la conexión. True cuando se abre el Socket, False cuando se cierra
    /// </summary>
    // volatile: se escribe desde el hilo del WebSocket y se lee desde el hilo principal
    private volatile bool _connectionEstablished = false;
    /// <summary>
    /// Si se ha establecido o no la conexión.
    /// </summary>
    public bool ConnectionEstablished { get { return _connectionEstablished; } }

    /// <summary>
    /// ID de la sesión creada por este ConnectionManager.
    /// </summary>
    // volatile: se escribe desde el hilo del WebSocket y se lee desde el hilo principal
    private volatile string _sessionID = null;

    /// <summary>
    /// ID de la sesión de la web creada.
    /// </summary>
    public string SessionID { get { return _sessionID; } }

    private string _baseURL = null;
    private const string _sessionURLSufix = "/game/";
    private const string _dataURLSufix = "/data/vr";

    private string GetWebSocketURL() { return "wss://" + _baseURL + _sessionURLSufix; }
    private string GetDataApiURL() { return "https://" + _baseURL + _dataURLSufix; }


    [SerializeField]
    private UnityEvent<ReceivedWebMessage> _onWebEventCalled;

    private bool _newWebMessage = false;
    private ReceivedWebMessage _currentMessage;

    /// <summary>
    /// La clase ya ha empezado, pero todavía no se ha podido enviar el mensaje inicial
    /// porque el WebSocket no está abierto o el servidor aún no ha dado un SessionID.
    /// Solo se toca desde el hilo principal.
    /// </summary>
    private bool _classStartPending = false;
    private float _classStartPendingSince = 0f;
    private bool _classStartPendingWarned = false;
    private const float ClassStartPendingWarnSeconds = 10f;

    private void Start()
    {
        SetBaseURL(_initialBaseUrl.Trim('/'));

        // ResetConnection(GetWebSocketURL());
        _clientID = SystemInfo.deviceUniqueIdentifier;
    }

    /// <summary>
    /// Comienza la conexión con el WebSocket
    /// </summary>
    public void StartConnection()
    {
        _socket.ConnectAsync();
    }

    /// <summary>
    /// Para la conexión con el WebSocket
    /// </summary>
    public void StopConnection()
    {
        _socket.CloseAsync();
    }

    public static void ResetConnection(string url = "")
    {
        if (Instance._socket != null)
        {
            Instance._socket.OnOpen -= Instance.OnOpen;
            Instance._socket.OnMessage -= Instance.OnMessage;
            Instance._socket.OnClose -= Instance.OnClose;

            if (Instance._socket.IsAlive)
            {
                Instance.StopConnection();
            }
        }

        // El estado de la conexión anterior ya no vale: si no lo limpiamos, ClassStarted podría
        // enviar el mensaje inicial con el SessionID de la sesión anterior mientras se abre el nuevo socket.
        Instance._connectionEstablished = false;
        Instance._sessionID = null;

        Instance._socket = new WebSocket(url != null && url != String.Empty ? url : Instance.GetWebSocketURL());

        Instance._socket.OnOpen += Instance.OnOpen;
        Instance._socket.OnMessage += Instance.OnMessage;
        Instance._socket.OnClose += Instance.OnClose;

        Instance.StartConnection();
    }

    private void OnEnable()
    {
        StartCoroutine(CheckForWebEvent());
    }

    /// <summary>
    /// Lanza el mensaje de configuración de sesión al servidor
    /// Se debe llamar cuando comience la clase y los estudiantes ya estén colocados
    /// </summary>
    public void ClassStarted()
    {
        _classStartPending = true;
        _classStartPendingSince = Time.unscaledTime;
        _classStartPendingWarned = false;
    }

    private void Update()
    {
        if (!_classStartPending) return;

        if (_connectionEstablished && IsSessionAvaliable())
        {
            _classStartPending = false;

            // si la clase se destruyó mientras esperábamos (p. ej. EndRoom) no hay nada que enviar
            if (!StudentManager.Exists || StudentManager.Instance.GetStudents().Count == 0)
            {
                Debug.LogWarning("Class start was pending, but there are no students anymore. Initial message not sent.");
                return;
            }

            SendInitialMessage();
        }
        else if (!_classStartPendingWarned
            && Time.unscaledTime - _classStartPendingSince > ClassStartPendingWarnSeconds)
        {
            _classStartPendingWarned = true;
            Debug.LogWarning("Still waiting for the WebSocket connection / session ID to send the initial message "
                + $"(connection established: {_connectionEstablished}).");
        }
    }

    /// <summary>
    /// Llamado cuando la conexión con el WebSocket se abre
    /// </summary>
    /// <param name="sender"> no utilizado </param>
    /// <param name="e"> no utilizado </param>
    private void OnOpen(object sender, System.EventArgs e)
    {
        _connectionEstablished = true;
        RequestNewSession();
    }

    /// <summary>
    /// Petición al servidor de una nueva sesión virtual
    /// </summary>
    private void RequestNewSession()
    {
        _sessionID = null;
        WebMessage message = new WebMessage(
            SentWebMessageType.CreateSession,
            _sessionID,
            _clientID);
        SendWebMessage(message);
    }

    /// <summary>
    /// Llamado cuando el WebSocket recibe un mensaje desde el servidor
    /// </summary>
    /// <param name="sender"> objeto que manda el mensaje </param>
    /// <param name="e"> Argumentos con los que se mandó el mensaje </param>
    private void OnMessage(object sender, WebSocketSharp.MessageEventArgs e)
    {
        Didascalia.Utils.Log.Info("Message received from WebSocket. Data: " + e.Data, this);

        ReceivedWebMessage message = new ReceivedWebMessage();
        TryDeserializeMessage(e.Data, ref message);

        /// CASOS
        /// 1 - Sesión recibida
        /// callEvent - Con una ID asociada, para llamar a uno de los eventos descritos por el botón pulsado en la web
        /// ...
        switch (message.type)
        {
            case "1":
                OnSessionReceived(message);
                break;
            case "error":
                Debug.LogError("Error reported from web. Data: " + message.data);
                break;
            case "callEvent":
                WebEventReceived(message);
                break;
            default:
                Debug.LogWarning('\'' + message.type + "' message type received from WebSocket not recognized.\n" +
                    "Message Data:" + e.Data);
                break;
        }
    }

    private void WebEventReceived(ReceivedWebMessage message)
    {
        _currentMessage = message;
        _newWebMessage = true;
    }

    IEnumerator CheckForWebEvent()
    {
        _newWebMessage = false;
        _currentMessage = new ReceivedWebMessage();

        while (gameObject.activeSelf)
        {
            yield return new WaitUntil(
                () => _newWebMessage
                );

            _onWebEventCalled.Invoke(_currentMessage);

            _newWebMessage = false;
        }
    }

    private WebStudent[] GenerateWebStudentsInfo()
    {
        List<Student> students = StudentManager.Instance.GetStudents();
        WebStudent[] webStudents = new WebStudent[students.Count];

        int i = 0;
        // Cogemos la posición del estudiante actual
        Vector2 firstPosition = new Vector2 { x = students[i].transform.position.x, y = -students[i].transform.position.z };

        foreach (Student st in students)
        {
            // Setteamos el nombre
            webStudents[i].nombre = st.name;

            // Posición del estudiante actual
            Vector2 currentPos;
            currentPos.x = st.transform.position.x;
            currentPos.y = -st.transform.position.z;

            // Calculamos la posición en función de la primera posición
            // Dividimos entre un factor para escalarlo a la página web
            Vector2 newPos = (firstPosition - currentPos) / 10.0f;
            webStudents[i].posicion = new VectorJson(newPos.x, newPos.y);

            ++i;
        }

        return webStudents;
    }

    /// <summary>
    /// Manda un mensaje al servidor con la información de los alumnos,
    /// además de hacer una request para crear los botones de la interfaz
    /// </summary>
    private async void SendInitialMessage()
    {
        WebStudent[] webStudents = GenerateWebStudentsInfo();

        WebOptions options;
        var optionsTexts = new string[WebEventTypeConflictCount];
        {
            optionsTexts[(int)WebEventType.Disrespect] = "Faltar el respeto";
            optionsTexts[(int)WebEventType.SitTogether] = "Sentarse juntos";
            optionsTexts[(int)WebEventType.StandUp] = "Levantarse";

            optionsTexts[(int)WebEventType.Hyperstimulation] = "Hiperestimulación";
            optionsTexts[(int)WebEventType.Frustration] = "Frustración";

            optionsTexts[(int)WebEventType.Disorganization] = "Desorganización";
            optionsTexts[(int)WebEventType.Impulsivity] = "Impulsividad";
            optionsTexts[(int)WebEventType.Inattention] = "Inatención";

            optionsTexts[(int)WebEventType.Restart] = "Restart";
        }
        foreach (var text in optionsTexts)
        {
            Didascalia.Utils.Error.DebugbreakFailIf(
                string.IsNullOrEmpty(text),
                "WebEventTypeConflictCount is set to " + WebEventTypeConflictCount + " but not all events have a text assigned.",
                this
            );
        }

        //options = new WebOptions
        //{
        //    opcionesGlobales = optionsTexts
        //};
        //InitialMessageData data = new InitialMessageData(webStudents, options);

        // esperamos al email sin bloquear el hilo principal (await vuelve al hilo principal de Unity)
        string email = await FirebaseClassroomManager.Instance.GetUserEmailAsync();

        SendWebMessage(new FirebaseSyncMessage(
            SessionID,
            email,
            FirebaseClassroomManager.Instance.ClassroomID));

        Debug.Log("CLASSROOM ID: " + FirebaseClassroomManager.Instance.ClassroomID.ToString());

        FirebaseClassroomManager.Instance.SetStreamingPin(SessionID);
    }

    /// <summary>
    /// Llamado cuando se recibe una sesión
    /// </summary>
    /// <param name="message"> Información de la sesión </param>
    private void OnSessionReceived(ReceivedWebMessage message)
    {
        // Esto corre en el hilo del WebSocket. GameDataManager consulta SessionID por su cuenta
        // en el hilo principal (así tampoco se pierde la sesión si aún no existe).
        _sessionID = message.data;
    }

    /// <summary>
    /// Si la sesión está disponible o no
    /// </summary>
    public bool IsSessionAvaliable() { return _sessionID != null && _sessionID != string.Empty; }

    /// <summary>
    /// Llamado al cerrar el WebSocket
    /// </summary>
    /// <param name="sender"></param>
    /// <param name="e"></param>
    private void OnClose(object sender, WebSocketSharp.CloseEventArgs e)
    {
        _connectionEstablished = false;
        _sessionID = null;

        Debug.Log("WEB SOCKET WAS CLOSED: " + e.Reason);
    }

    /// <summary>
    /// Manda un mensaje al WebSocket
    /// </summary>
    /// <param name="message"> Mensaje a enviar </param>
    public void SendWebMessage(object message)
    {
        if (_socket != null && _socket.IsAlive)
        {
            var jsonData = JsonConvert.SerializeObject(message);
            _socket.SendAsync(jsonData, null);
        }
        else
        {
            Debug.LogError("Tried sending messaged to closed WebSocket.");
        }
    }

    /// <summary>
    /// Manda una UnityWebRequest a la URL que tenga asignada el ConnectionManager
    /// </summary>
    /// <param name="jsonData"> Datos a enviar en formato JSON </param>
    public void SendJsonData(string jsonData)
    {
        StartCoroutine(SendJsonDataCoroutine(jsonData));
    }

    public void SetBaseURL(string newURL)
    {
        _baseURL = newURL;
    }

    /// <summary>
    /// Corrutina que manda una Web Request a la URL designad
    /// </summary>
    /// <param name="jsonData"> Datos a enviar en formato JSON </param>
    private IEnumerator SendJsonDataCoroutine(string jsonData)
    {
        using (UnityWebRequest www = UnityWebRequest.Post(GetDataApiURL(), jsonData, "application/json"))
        {
            yield return www.SendWebRequest();

            if (www.result != UnityWebRequest.Result.Success)
            {
                // EN CASO DE ERROR DEBERÍAMOS DEVOLVER EL JSON Y SUMARLO A LO QUE TENGAMOS ANTERIORMENTE (?)
                Debug.Log("ERROR enviando json: " + www.error);
                // GameManager.Instance.LostSessionConnection();
            }
            else
            {
                Debug.Log(www.downloadHandler.text);
            }
        }
    }

    private void OnDestroy()
    {
        StopAllCoroutines();
    }

    /// <summary>
    /// Intenta deserializar el mensaje recibido en un objeto ReceivedWebMessage.
    /// </summary>
    /// <param name="data">Datos del mensaje en formato JSON.</param>
    /// <param name="message">Referencia al objeto MessageReceived donde se almacenar  el mensaje deserializado.</param>
    /// <returns>True si el mensaje se deserializ  correctamente, False en caso contrario.</returns>
    private bool TryDeserializeMessage(string data, ref ReceivedWebMessage message)
    {
        try
        {
            message = JsonConvert.DeserializeObject<ReceivedWebMessage>(data);
            return true;
        }
        catch (Exception ex)
        {
            Debug.LogError($"Error al procesar el mensaje Web. Excepción: {ex.Message}");
            return false;
        }
    }
}