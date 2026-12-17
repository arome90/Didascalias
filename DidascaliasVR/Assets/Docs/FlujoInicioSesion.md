# Flujo de una sesión: desde que arranca el juego hasta que se cierra la sala

Este documento describe qué ocurre, y en qué orden, desde que se abre la aplicación en las gafas hasta que el facilitador cierra la sala. Está basado en la lectura del código (rama `Didascalia-Remaster`), no en una ejecución. Los puntos que no he podido comprobar se marcan como tal.

## Vocabulario

| Término | Significado en el código |
|---|---|
| **Sala** (`salaID`, `ClassroomID`) | Un nodo de `classroom_configs/{id}` en Firebase Realtime Database. Lo crea la web del facilitador y lleva la configuración del aula. |
| **Sesión** (`SessionID`) | Identificador que devuelve el servidor web (`cyclops`) cuando el juego abre el WebSocket. Se usa como PIN de streaming y como nombre de los datos de telemetría. |
| **Gafas / dispositivo** | `SystemInfo.deviceUniqueIdentifier`. Es el vínculo entre la sala y el juego: la sala guarda `activeHeadsetId`. |
| **Facilitador** | Usuario de la web que crea la sala y envía comandos (`comando_facilitador`). |

## Escenas y objetos persistentes

- Escenas del build ([EditorBuildSettings](../../ProjectSettings/EditorBuildSettings.asset)): `newMenu` (la primera) y `newClass`.
- `Singleton<T>` ([Singleton.cs](../Scripts/Utils/Singleton.cs)) llama a `DontDestroyOnLoad` salvo que `_destroyOnLoad` sea `true`, y destruye cualquier duplicado.
- Los gestores que viven en `newMenu` y sobreviven al cambio de escena son `SceneChanger`, `ClassManager`, `WebDashboardManager` y `FirebaseClassroomManager`.
- `GameDataManager` fija `_destroyOnLoad = true`: se destruye con cada cambio de escena y lo crea de nuevo la escena siguiente. Está en `newMenu` y en `newClass`.
- `StudentManager` está en un prefab ([StudentManager.prefab](../Prefabs/Managers/StudentManager.prefab)).

## Resumen

```mermaid
sequenceDiagram
    autonumber
    participant J as Jugador/Facilitador
    participant M as Escena newMenu
    participant FB as Firebase RTDB
    participant W as Servidor web (WebSocket)
    participant C as Escena newClass

    Note over M,FB: 1. Arranque
    M->>FB: Awake: FetchClassroomIDFromFirebase (sala con activeHeadsetId = este dispositivo)
    FB-->>M: ClassroomID, escucha comando_facilitador
    M->>W: (el socket aún no está abierto)

    Note over J,C: 2. Entrar en la sala
    J->>M: Pulsa "Entrar" (EnterButton.EntrarNaSala) o llega comando StartRoom
    M->>FB: StartRoom: lee la configuración de la sala
    FB-->>M: ClassSettings
    M->>C: ClassManager.StartFirebaseClass: SceneChanger.ChangeScene("newClass")
    M->>W: WebDashboardManager.ResetConnection()
    W-->>M: OnOpen, CreateSession, devuelve SessionID
    M->>M: GameDataManager adopta el SessionID (Update)

    Note over C,W: 3. Clase en marcha
    C->>C: ClassManager.StartClass: aula, alumnos, mesas
    C->>W: ClassStarted: FirebaseSyncMessage (deviceID, email, salaID)
    C->>FB: ativo="sim", Alunos, pinStreaming=SessionID

    Note over J,FB: 4. Durante la sesión
    J->>FB: comandos (conflictos, TextToSpeech, sonidos...)
    FB-->>C: OnCommandReceived: ProcessFirebaseCommand
    C->>W: telemetría (lotes) y Firebase data/{SessionID}

    Note over J,M: 5. Cierre
    J->>FB: comando EndRoom
    FB-->>C: ProcessFirebaseCommand: EndRoom
    C->>M: ChangeScene("newMenu"): DestroyClass + ResetConnection
```

---

## 1. Arranque de la aplicación (escena `newMenu`)

1. **Singletons.** Se crean los gestores persistentes de la escena `newMenu`.
2. **Firebase** ([FirebaseClassroomManager.cs](../_IMPORTED-JP/FirebaseClassroomManager.cs), `Awake`):
   - `CheckAndFixDependenciesAsync()` inicializa Firebase y pone `_firebaseReady = true`.
   - Si todavía no hay `ClassroomID`, llama a `FetchClassroomIDFromFirebase()`. Esa función lee todo `classroom_configs`, se queda con las salas cuyo `activeHeadsetId` coincide con este dispositivo y elige la de `criadoEm` más reciente.
   - Con la sala elegida guarda `ClassroomID`, empieza a escuchar `comando_facilitador` (`ListenForEventsOnCurrentClassroom`) y descarga en segundo plano el email del facilitador (`GetUserEmailAsync`).
   - Al empezar a escuchar, los comandos que ya existían se marcan como gestionados (`_handledCommandKeys`) para no reejecutar los de sesiones anteriores.
3. **Servidor web** ([WebDashboardManager.cs](../Scripts/WebCommunication/WebDashboardManager.cs), `Start`): fija la URL base (`cyclops-dev.uab.cat` por defecto, campo serializado `_initialBaseUrl`) y guarda `ClientID = deviceUniqueIdentifier`. **El WebSocket aún no se abre.**
4. **Selector de servidor** ([DropdownServer.cs](../Scripts/WebCommunication/Connection/DropdownServer.cs)): al cambiar entre `Dev` y `Prod` llama a `WebDashboardManager.ResetConnection(url)`. Por eso el socket puede abrirse en el menú, antes de entrar en la sala.
5. **Menú.** [SessionUIDisplay.cs](../Scripts/Menu/UI/SessionUIDisplay.cs) espera a `IsSessionAvaliable()`. Cuando el servidor ya ha dado un `SessionID`, lo muestra y activa su botón.

> `MetaEntitlementCheck` ([MetaEntitlementCheck.cs](../Scripts/Utils/MetaEntitlementCheck.cs)) comprueba la licencia de Meta, pero no he encontrado referencias suyas en ninguna escena ni prefab. Todo indica que hoy no se ejecuta. Su `appId` sigue siendo el texto de ejemplo `TU_APP_ID_AQUI`.

## 2. Entrar en la sala

Hay dos disparadores y ambos acaban en el mismo sitio.

**a) Botón del menú.** `EnterButton.EntrarNaSala()` ([EnterButton.cs](../_IMPORTED-JP/EnterButton.cs), dentro del prefab `FinalUI`) oculta los paneles, muestra el de carga y desactiva el botón. Después llama a `FirebaseClassroomManager.StartRoom(callback)`.

**b) Comando remoto.** Llega `tipo_conflito == "StartRoom"` por `comando_facilitador` y `ProcessFirebaseCommand` llama a `StartRoom(ClassManager.Instance.StartFirebaseClass)`.

`StartRoom` ([FirebaseClassroomManager.cs:339](../_IMPORTED-JP/FirebaseClassroomManager.cs)):

- Si Firebase aún no está listo (`_firebaseReady` es `false` o `_dbReference` es `null`), espera a que termine de inicializarse y se vuelve a llamar a sí misma. Si la inicialización falla, invoca el callback con `wasSuccesful = false`.
- Si `ClassroomID` está vacío, vuelve a buscar la sala de este dispositivo, igual que en el arranque.
- Si ya hay `ClassroomID`, lee directamente `classroom_configs/{ClassroomID}` y vuelve a llamar a `ListenForEventsOnCurrentClassroom()` (necesario tras un `EndRoom`, que deja de escuchar; si ya se está escuchando esa sala, no hace nada).
- En ambos casos construye un `ClassSettings` con `ReadClassSettings`: `numBoys`, `numGirls`, `numDesks`, `shape`, `rows`, `cols`, `radius`, `maxDesksInSemiCircle`, `posicao_alunos` y, si existen, `numTEA` y `numADHD`.
- Invoca **siempre** el callback con un `StartRoomResult`, también en los fallos: error de lectura en Firebase, sala que ya no existe (`ClassroomID` se pone a `null` para volver a buscarla), configuración incompleta de la sala (campos que faltan) o Firebase no disponible. En esos casos `wasSuccesful` es `false` y `errorText` lleva el motivo.
- En el callback de `EnterButton`, `OnStartRoomResolve` decide: si falló, muestra `errorText` durante 4 s y vuelve al menú principal, y el botón se rehabilita; si tuvo éxito, llama a `ClassManager.StartFirebaseClass`.

## 3. Cambio de escena y creación de la sesión web

`ClassManager.StartFirebaseClass(result)` ([ClassManager.cs:515](../Scripts/Singletons/ClassManager.cs)), solo si `result.settings != null`:

1. Guarda los ajustes en `_settings`.
2. `SceneChanger.ChangeScene("newClass")` ([SceneChanger.cs](../Scripts/Singletons/SceneChanger.cs)): fundido a negro, `LoadSceneAsync(..., Single)`, evento `OnSceneChanged(escenaAnterior, escenaNueva)` y fundido de entrada.
3. `WebDashboardManager.ResetConnection()` se llama justo después, sin esperar a que termine la carga:
   - Cierra el socket anterior, si lo hay, y crea uno nuevo contra `wss://{base}/game/`.
   - `OnOpen` marca `_connectionEstablished = true` y llama a `RequestNewSession()`, que envía un mensaje de tipo `CreateSession (1)` con el `ClientID`.
   - `ResetConnection` pone antes `_connectionEstablished = false` y `_sessionID = null`, para no reutilizar el estado de la conexión anterior.
   - Cuando llega un mensaje de tipo `"1"`, `OnSessionReceived` (hilo del socket) solo guarda el `SessionID`.
   - `GameDataManager` consulta `WebDashboardManager.SessionID` en `Start` y en cada `Update` (`TryAdoptWebSession`). Cuando el ID cambia, llama a `CreateNewEntry`, así no se pierde aunque el manager se haya creado después.
   - `CreateNewEntry` es idempotente y usa `lock`. Si había otra sesión abierta, cierra su fichero y descarta lo que tuviera pendiente de enviar. Después reinicia los buffers y, si el modo es `LocalOnly` o `Both`, abre un fichero en `persistentDataPath/SessionData/{SessionID}_{fecha}.json`.

## 4. Arranque de la clase

`ClassManager` se suscribe a `SceneChanger.OnSceneChanged` en su `Start`. `ActivateClassOnSceneChanged` llama a `StartClass()` solo si la transición es de `Menu`/`newMenu` a `Class`/`newClass`. Si no existe `SceneChanger` (escena ejecutada sola) y `_autoStartInStandalone` está activo, `StartClass()` se llama directamente desde `Start`.

`StartClass()` ([ClassManager.cs:525](../Scripts/Singletons/ClassManager.cs)):

1. `GenerateClass()`: coloca las mesas según `ClassSettings.Shape` (cuadrada, circular o en U).
2. `AddStudentsToDesks()`: pide a `StudentManager.GenerateStudents()` los alumnos y los asigna a mesas con `SetStudentToDesk`. El array `StudentPositions` indica el tipo de cada mesa (`3` = TEA, `2` = TDAH, `1` = normativo). Al final reconstruye el NavMesh.
3. `WebDashboardManager.ClassStarted()` solo marca el arranque como pendiente. `WebDashboardManager.Update()` llama a `SendInitialMessage()` cuando hay conexión y `SessionID` (si pasan 10 s esperando, registra un aviso; si ya no hay alumnos, lo descarta). `SendInitialMessage()`:
   - Espera el email del facilitador (`GetUserEmailAsync`).
   - Envía un `FirebaseSyncMessage` (tipo `Init`) con `deviceID`, `email` y `salaID`.
   - Escribe `pinStreaming = SessionID` en la sala (`SetStreamingPin`).
4. `FirebaseClassroomManager.StartFirebaseSession(students)`:
   - Escribe `situacao_atual/ativo = "sim"`.
   - Escribe `Alunos/AlunoN` con `nome` y `condicao` (`ADHD`, `TEA` o `Típico`).
   - Si Firebase o el `ClassroomID` aún no están listos, guarda la petición en `_pendingSessionStart` y la reintenta en cuanto se resuelven.

## 5. Durante la sesión

- **Comandos del facilitador.** Los eventos `ChildAdded` de `comando_facilitador` llegan en otro hilo. `OnCommandReceived` los encola y `Update` los ejecuta en el hilo principal con `ProcessFirebaseCommand`. Cada comando se registra además como `EventData` en `GameDataManager`.
  - Acciones: `TakeMaterialAll`, `ResetAllStudents`, `ResetSingleStudent`, `TextToSpeech` (llama a `Student.Speak`), `PlaySound`, `Make Students Laugh/Talk`.
  - Conflictos: `HyperstimulationConflict`, `GetDistractedTEAConflict`, `BotherSomeoneConflict`, etc.
  - `StartRoom` y `EndRoom`, que son los que abren y cierran la sala.
- **Eventos del WebSocket.** Los mensajes `callEvent` se guardan y `CheckForWebEvent` los publica en `_onWebEventCalled`, que llega a `ClassManager.OnWebEventCalled`. Ahí se genera el conflicto correspondiente o se atiende `Restart`.
- **Reinicio.** `Restart` (`ClassManager.RestartClass`) hace fundido y vuelve a llamar a `StartClass()` **sin cambiar de escena**. Repite los pasos 1 a 4 de la sección 4.
- **Telemetría** (`GameDataManager.SendData`):
  - Si el modo incluye local, escribe cada registro al instante en el fichero de la sesión.
  - Si incluye remoto, acumula en un buffer y lo envía cuando hay 50 elementos (`maxPlayerDataCount`) o cada 5 s (`timer`). El lote va por HTTP POST a `https://{base}/data/vr` y a Firebase en `data/{SessionID}/{SessionID}_{n}`.
  - En el código, el modo por defecto es `LocalOnly`, pero es un campo serializado y las escenas pueden sobrescribirlo.

## 6. Cierre de la sala

1. El facilitador envía `tipo_conflito == "EndRoom"`.
2. `ProcessFirebaseCommand` ejecuta `SceneChanger.ChangeScene("newMenu", onFadeOut)` y, a continuación, `FirebaseClassroomManager.EndFirebaseSession()`. Esta última pone `situacao_atual/ativo = "nao"`, deja de escuchar comandos y borra `comando_facilitador`. Cuando termina el fundido a negro y antes de cargar la escena, el `onFadeOut` hace dos cosas:
   - `ClassManager.DestroyClass()`: `StudentManager.DestroyStudents()` y `CleanClass()` (destruye alumnos y mesas).
   - `WebDashboardManager.ResetConnection()`: cierra el WebSocket de la sesión y abre uno nuevo, que pide otra sesión.
3. Al cargar `newMenu`, el `GameDataManager` de `newClass` se destruye. Su `OnDestroy` envía el lote pendiente y cierra el JSON local (`]}`).
4. El menú vuelve a mostrar un `SessionID` nuevo cuando llega el del servidor.

### Cierre de la aplicación

- `GameDataManager.OnApplicationQuit` y `OnDestroy` vacían el buffer remoto y cierran el fichero local.
- `FirebaseClassroomManager.OnDestroy` llama a `EndFirebaseSession()`: pone `ativo = "nao"`, deja de escuchar comandos y borra `comando_facilitador`.
- `TitleMenuFunctionProvider.ExitApplication()` solo llama a `Application.Quit()`.

---

## Puntos a revisar que he visto leyendo el código

Pendientes de resolver. Ordenados de más a menos relevantes.

1. **`InitialMessageData` se construye y no se envía.** En `SendInitialMessage` se genera la lista de alumnos con posiciones y el catálogo de botones, pero solo se manda el `FirebaseSyncMessage`.

## Fuera de alcance

No he trazado el streaming WebRTC (`StreamManager`, `SignalingServer`, `WebSocketServer`), la conexión con el LLM (`LLMNetworkManager`) ni la voz con Azure. Son flujos paralelos al de sesión.
