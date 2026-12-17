using UnityEngine;

/// <summary>
/// Configuración del servicio Azure CLU (Conversational Language Understanding) para un idioma.
/// AzureManagerCLU elige la configuración según LanguageManager.ActiveLanguage.
/// </summary>
[CreateAssetMenu(fileName = "AzureCLUConfig", menuName = "ScriptableObjects/AzureCLUConfig")]
public class AzureCLUConfig : ScriptableObject
{
    public bool IsImplemented = true;
    
    [Header("Credenciales de Azure CLU")]
    [SerializeField, Tooltip("Language resource Azure endpoint. Must end with '/'")]
    private string _endpoint = "https://<RESOURCE>.cognitiveservices.azure.com/";
    [SerializeField, Tooltip("Subscription key for the resource")]
    private string _subscriptionKey = "<TU_CLAVE_AQUI>";

    [Header("Model Settings")]
    [SerializeField, Tooltip("Nombre del proyecto CLU en Language Studio")]
    private string _projectName = "<NOMBRE_DEL_PROYECTO>";
    [SerializeField, Tooltip("Nombre del despliegue (deployment) del proyecto")]
    private string _deploymentName = "<NOMBRE_DEL_DESPLIEGUE>";
    [SerializeField]
    private string _apiVersion = "2024-11-01";

    public string Endpoint => _endpoint;
    public string SubscriptionKey => _subscriptionKey;
    public string ProjectName => _projectName;
    public string DeploymentName => _deploymentName;
    public string ApiVersion => _apiVersion;
}
