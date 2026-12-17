using System.Collections;
using UnityEngine;
using TMPro;
using Firebase.Database;
using Firebase.Extensions;
using UnityEngine.UI;
using UnityEditor;

public class EnterButton : MonoBehaviour
{
    [SerializeField]
    private Button _button;

    [Header("Conexão com a Equipe")]
    public ClassSettings configuracaoDaSala;

    [Header("Paineis da Interface")]
    public GameObject mainMenuPanel;
    public GameObject connectDevicePanel;
    public GameObject settingsPanel;
    public GameObject creditsPanel;
    public GameObject loadingPanel;

    [Header("Elementos de Erro")]
    public GameObject mensagemErro;

    private DatabaseReference dbReference;

    void Start()
    {
        Firebase.FirebaseApp.CheckAndFixDependenciesAsync().ContinueWithOnMainThread(task => {
            if (task.Result == Firebase.DependencyStatus.Available)
            {
                dbReference = FirebaseDatabase.DefaultInstance.RootReference;
                Debug.Log("<color=#00FF00>[Firebase]</color> Pronto para conectar!");
            }
        });
    }

    public void OpenConnectDeviceScreen() { HideAllPanels(); if (connectDevicePanel != null) connectDevicePanel.SetActive(true); }
    public void OpenSettingsScreen() { HideAllPanels(); if (settingsPanel != null) settingsPanel.SetActive(true); }
    public void OpenCreditsScreen() { HideAllPanels(); if (creditsPanel != null) creditsPanel.SetActive(true); }
    public void ReturnToMainMenu() { HideAllPanels(); if (mainMenuPanel != null) mainMenuPanel.SetActive(true); }

    private void HideAllPanels()
    {
        if (mainMenuPanel != null) mainMenuPanel.SetActive(false);
        if (connectDevicePanel != null) connectDevicePanel.SetActive(false);
        if (settingsPanel != null) settingsPanel.SetActive(false);
        if (creditsPanel != null) creditsPanel.SetActive(false);
        if (loadingPanel != null) loadingPanel.SetActive(false);
    }

    public void EntrarNaSala()
    {
        HideAllPanels();
        if (mensagemErro != null) mensagemErro.SetActive(false);
        if (loadingPanel != null) loadingPanel.SetActive(true);

        _button.interactable = false;
        FirebaseClassroomManager.Instance.StartRoom((action) =>
        {
            _button.interactable = !action.wasSuccesful;
            OnStartRoomResolve(action);
            if (action.wasSuccesful) ClassManager.Instance.StartFirebaseClass(action);
        });
    }

    private void OnStartRoomResolve(FirebaseClassroomManager.StartRoomResult result)
    {
        if (result.wasSuccesful)
        {
            configuracaoDaSala = result.settings;
        }
        else
        {
            ShowErrorOnRoomNotFound(string.IsNullOrEmpty(result.errorText) ? "Nao foi possivel entrar na sala." : result.errorText);
            ReturnToMainMenu();
        }
    }

    private void ShowErrorOnRoomNotFound(string textoDoErro)
    {
        if (mensagemErro != null)
        {
            TMP_Text textoUI = mensagemErro.GetComponentInChildren<TMP_Text>();
            if (textoUI != null) textoUI.text = textoDoErro;

            mensagemErro.SetActive(true);
            StartCoroutine(EsconderErroAposTempo());
        }
    }

    private IEnumerator EsconderErroAposTempo()
    {
        yield return new WaitForSeconds(4f);
        if (mensagemErro != null) mensagemErro.SetActive(false);
    }
}