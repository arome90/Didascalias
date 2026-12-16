using UnityEngine;
using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace Didascalia
{
    public class ConversationalFlowAnalyzer : Singleton<ConversationalFlowAnalyzer>
    {
        [Header("Referencias")]
        [SerializeField] private MicrophoneInputHandler micHandler;

        [Header("Seguridad de Telemetría")]
        [SerializeField] private float sttTimeoutSeconds = 10f;

        // OLD
        // private float _lastTurnEndTime = -1f;
        // private float _currentTurnStartTime;
        // private string _currentSpeaker;
        // private bool _isTurnActive = false;
        // private bool _wasCurrentTurnInterruption = false;
        // private string _interruptedSpeaker = "";

        // Estructura interna para rastrear cada turno activo de forma independiente
        private class ActiveTurn
        {
            public float StartTime;
            public float LatencyFromPrior;
            public bool WasInterruption;
            public string SpokenText;
        }

        // Diccionario de hablantes activos en este momento (permite solapamientos)
        private readonly Dictionary<string, ActiveTurn> _activeTurns = new Dictionary<string, ActiveTurn>();

        // Marca de tiempo del último turno que finalizó (para calcular Wait Time)
        private float _lastTurnEndTime = -1f;

        // Borrador del turno del profesor esperando la transcripción de Azure STT
        private TurnData _pendingTeacherTurn = null;
        private float _pendingTurnTimestamp = 0f;

        protected override void Awake()
        {
            _destroyOnLoad = true;
            base.Awake();
        }

        private void OnEnable()
        {
            if (micHandler == null)
                micHandler = GetComponent<MicrophoneInputHandler>();

            if (micHandler != null)
            {
                micHandler.OnSpeechStarted += OnUserStarted;
                micHandler.OnSpeechEnded += OnUserEnded;
            }
        }

        private void OnDisable()
        {
            if (micHandler != null)
            {
                micHandler.OnSpeechStarted -= OnUserStarted;
                micHandler.OnSpeechEnded -= OnUserEnded;
            }

            FlushPendingTeacherTurn("[Sin transcripción - Cierre de sesión]", 0f, 0f);
        }

        private void Update()
        {
            if (_pendingTeacherTurn != null && (Time.time - _pendingTurnTimestamp) >= sttTimeoutSeconds)
            {
                Debug.LogWarning("[TurnTaking] Timeout esperando transcripción de Azure STT. Guardando TurnData sin texto.");
                FlushPendingTeacherTurn("[Sin transcripción - Timeout STT]", 0f, 0f);
            }
        }

        private void OnUserStarted(string speakerId) => OnSpeakerStarted("Teacher");
        private void OnUserEnded(string speakerId) => OnSpeakerEnded("Teacher");

        /// <summary>
        /// Se invoca cuando cualquier participante (Teacher o un Student por su nombre) empieza a hablar.
        /// Si ya hay alguien hablando, registra la interrupción sin cerrar el turno previo.
        /// </summary>
        public void OnSpeakerStarted(string speakerId, string spokenText = "")
        {
            // Evitar duplicados si el mismo hablante dispara el evento dos veces seguidas
            if (_activeTurns.ContainsKey(speakerId)) return;

            float now = Time.time;

            // Si hay al menos otra persona hablando actualmente, este inicio es una interrupción
            bool isInterruption = _activeTurns.Count > 0;

            float waitTime = 0f;
            if (!isInterruption && _lastTurnEndTime > 0f)
            {
                waitTime = now - _lastTurnEndTime;
            }
            
            if (isInterruption)
            {
                string activeSpeakers = string.Join(", ", _activeTurns.Keys);
                Debug.LogWarning($"[TurnTaking] ¡INTERRUPCIÓN! {speakerId} empezó a hablar mientras hablaba: {activeSpeakers}.");
            }
            else
            {
                Debug.Log($"[TurnTaking] {speakerId} inició voz en t={now:F2}s. Wait Time: {waitTime:F2}s");
            }

            // Registramos el nuevo turno activo sin cerrar los anteriores
            _activeTurns[speakerId] = new ActiveTurn
            {
                StartTime = now,
                LatencyFromPrior = waitTime,
                SpokenText = spokenText,
                WasInterruption = isInterruption
            };
        }

        /// <summary>
        /// Se invoca cuando cualquier participante termina de hablar.
        /// </summary>
        public void OnSpeakerEnded(string speakerId, string finalSpokenText = null)
        {
            if (!_activeTurns.TryGetValue(speakerId, out ActiveTurn finishedTurn)) return;

            float now = Time.time;
            float duration = now - finishedTurn.StartTime;

            // Eliminamos únicamente a este hablante de los turnos activos
            _activeTurns.Remove(speakerId);

            // Actualizamos el fin del último turno solo si ya no queda nadie hablando,
            // o bien como referencia temporal más reciente de cierre de intervención
            _lastTurnEndTime = now;

            // Si se pasa texto al finalizar (ej. tras STT), sobrescribe al inicial
            string textToSave = !string.IsNullOrEmpty(finalSpokenText) ? finalSpokenText : finishedTurn.SpokenText;

            TurnData turnRecord = new TurnData(
                speaker: speakerId,
                startTime: (float)Math.Round(finishedTurn.StartTime, 2),
                endTime: (float)Math.Round(now, 2),
                duration: (float)Math.Round(duration, 2),
                latency: (float)Math.Round(finishedTurn.LatencyFromPrior, 2),
                wasInterruption: finishedTurn.WasInterruption,
                spokenText: textToSave
            );

            // Si es el docente y aún no tiene texto, lo retenemos unos instantes esperando a Azure STT
            if (speakerId == "Teacher" && string.IsNullOrEmpty(textToSave))
            {
                // Si hubiera un turno anterior pendiente sin cerrar por algún error, lo enviamos antes
                if (_pendingTeacherTurn != null)
                {
                    FlushPendingTeacherTurn("[Sin transcripción]", 0f, 0f);
                }

                _pendingTeacherTurn = turnRecord;
                _pendingTurnTimestamp = now;
                return;
            }

            // Si ya tiene texto (ej. Alumno), calculamos también su WPM y SPS
            if (!string.IsNullOrEmpty(textToSave) && duration > 0f)
            {
                turnRecord.WordsPerMinute = CalculateWordsPerMinute(textToSave, duration);
                turnRecord.SyllablesPerSecond = CalculateSyllablesPerSecond(textToSave, duration);
            }

            // Para alumnos (que ya traen su texto) o turnos ya completos, enviamos directamente
            if (GameDataManager.Instance != null)
            {
                GameDataManager.Instance.SendData(turnRecord);
            }
        }

        /// <summary>
        /// Llamado por AzureManagerSpeech cuando llega el texto transcrito (o si falla/se omite).
        /// Completa el TurnData pendiente del docente y lo envía unificado a GameDataManager.
        /// </summary>
        public void CompleteTeacherTurn(string transcribedText, float wpm = 0f, float sps = 0f)
        {
            FlushPendingTeacherTurn(transcribedText, wpm, sps);
        }

        private void FlushPendingTeacherTurn(string text, float wpm, float sps)
        {
            if (_pendingTeacherTurn == null) return;

            _pendingTeacherTurn.SpokenText = text;
            _pendingTeacherTurn.WordsPerMinute = wpm;
            _pendingTeacherTurn.SyllablesPerSecond = sps;

            if (GameDataManager.Instance != null)
            {
                GameDataManager.Instance.SendData(_pendingTeacherTurn);
            }

            _pendingTeacherTurn = null;
        }

        /// <summary>
    /// Calcula Palabras por Minuto (WPM).
    /// Rango docente normal: 130 - 160 WPM.
    /// </summary>
    public static float CalculateWordsPerMinute(string text, float durationSeconds)
    {
        if (durationSeconds <= 0f || string.IsNullOrWhiteSpace(text)) return 0f;

        string[] words = text.Split(new char[] { ' ', '.', ',', '!', '?' }, StringSplitOptions.RemoveEmptyEntries);
        float minutes = durationSeconds / 60f;

        return (float)Math.Round(words.Length / minutes, 2);
    }

    /// <summary>
    /// Estimación aproximada de Sílabas por Segundo (SPS)
    /// contando los grupos vocálicos del texto transcrito.
    /// Rango docente óptimo en español: 4.5 - 6.5 SPS.
    /// </summary>
    public static float CalculateSyllablesPerSecond(string text, float durationSeconds)
    {
        if (durationSeconds <= 0f || string.IsNullOrWhiteSpace(text)) return 0f;

        // Expresión regular para contar núcleos vocálicos en español
        MatchCollection matches = Regex.Matches(text.ToLower(), @"[aáeéiíoóuúü]+");
        int estimatedSyllables = matches.Count;

        return (float)Math.Round(estimatedSyllables / durationSeconds, 2);
    }
    }
}