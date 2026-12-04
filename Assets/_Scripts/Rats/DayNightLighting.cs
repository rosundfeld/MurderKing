using UnityEngine;

//Fades the scene's sun and ambient light to a cold dim blue at night and back at dawn.
//Day values are whatever the scene was lit with.
public class DayNightLighting : MonoBehaviour
{
    [SerializeField] private Color nightSunColor = new Color(0.45f, 0.55f, 1f);
    [SerializeField, Range(0f, 1f)] private float nightSunIntensity = 0.25f;
    [SerializeField, Range(0f, 1f)] private float nightAmbient = 0.3f;
    [SerializeField] private float transitionSeconds = 3f;

    private Light sun;
    private Color daySunColor;
    private float daySunIntensity;
    private Color dayAmbientColor;
    private float dayAmbientIntensity;
    private float nightAmount;

    private void Start()
    {
        sun = RenderSettings.sun;
        if (sun == null)
        {
            foreach (Light sceneLight in FindObjectsByType<Light>(FindObjectsSortMode.None))
            {
                if (sceneLight.type == LightType.Directional)
                {
                    sun = sceneLight;
                    break;
                }
            }
        }
        if (sun != null)
        {
            daySunColor = sun.color;
            daySunIntensity = sun.intensity;
        }
        dayAmbientColor = RenderSettings.ambientLight;
        dayAmbientIntensity = RenderSettings.ambientIntensity;
    }

    private void Update()
    {
        float target = GameManager.Instance.IsNight() ? 1f : 0f;
        if (Mathf.Approximately(nightAmount, target))
        {
            return;
        }
        nightAmount = Mathf.MoveTowards(nightAmount, target, Time.deltaTime / transitionSeconds);

        if (sun != null)
        {
            sun.color = Color.Lerp(daySunColor, nightSunColor, nightAmount);
            sun.intensity = Mathf.Lerp(daySunIntensity, daySunIntensity * nightSunIntensity, nightAmount);
        }
        //Covers both ambient modes: Color/Trilight use ambientLight, Skybox uses ambientIntensity
        RenderSettings.ambientLight = Color.Lerp(dayAmbientColor, dayAmbientColor * nightAmbient, nightAmount);
        RenderSettings.ambientIntensity = Mathf.Lerp(dayAmbientIntensity, dayAmbientIntensity * nightAmbient, nightAmount);
    }
}
