using System;
using TMPro;
using UnityEngine;

//Big temporary announcements: dawn, dusk with the leftovers -> ammo summary, rat waves, trap placement errors
public class RushBannerUI : MonoBehaviour
{
    [SerializeField] private GameObject bannerGameObject;
    [SerializeField] private TextMeshProUGUI bannerText;
    [SerializeField] private float duskDuration = 7f;
    [SerializeField] private float shortDuration = 2.5f;

    private float bannerTimer;

    private void Start()
    {
        GameManager.Instance.OnDayNightChanged += GameManager_OnDayNightChanged;
        RushEconomy.Instance.OnSurplusConverted += RushEconomy_OnSurplusConverted;
        if (RatManager.Instance != null)
        {
            RatManager.Instance.OnWaveStarted += RatManager_OnWaveStarted;
            RatManager.Instance.OnTrapPlaceFailed += RatManager_OnTrapPlaceFailed;
        }
        Hide();
    }

    private void OnDestroy()
    {
        if (RatManager.Instance != null)
        {
            RatManager.Instance.OnWaveStarted -= RatManager_OnWaveStarted;
            RatManager.Instance.OnTrapPlaceFailed -= RatManager_OnTrapPlaceFailed;
        }
    }

    //Dusk is announced by the leftovers summary, which arrives right after
    private void GameManager_OnDayNightChanged(object sender, EventArgs e)
    {
        if (!GameManager.Instance.IsNight())
        {
            Show($"AMANHECEU! DIA {GameManager.Instance.GetDayNumber()}\no carrinho foi consertado, bora cozinhar", shortDuration);
        }
    }

    private void RushEconomy_OnSurplusConverted(object sender, RushEconomy.OnSurplusConvertedEventArgs e)
    {
        string message = $"ANOITECEU! os ratos gigantes estão vindo\n" +
                         $"produzida: {e.foodProduced} · vendida: {e.foodSold} · excedente: {e.foodSurplus} · lixo: {e.foodTrashed}\n" +
                         $"{e.foodSurplus} comidas excedentes convertidas em {e.ammoReceived} munições";
        if (e.foodTrashed > 0 && RatManager.Instance != null)
        {
            message += $"\n<color=#FF5050>o lixo atraiu +{RatManager.Instance.GetExtraRatsForTrash(e.foodTrashed)} ratos</color>";
        }
        Show(message, duskDuration);
    }

    private void RatManager_OnWaveStarted(object sender, EventArgs e)
    {
        Show($"ONDA {RatManager.Instance.GetWave()}/{RatManager.Instance.GetWavesPerNight()}\nRATOS!", shortDuration);
    }

    private void RatManager_OnTrapPlaceFailed(string reason)
    {
        Show(reason, shortDuration);
    }

    private void Update()
    {
        if (bannerTimer <= 0f)
        {
            return;
        }

        bannerTimer -= Time.deltaTime;
        if (bannerTimer <= 0f)
        {
            Hide();
        }
    }

    private void Show(string message, float duration)
    {
        bannerText.text = message;
        bannerTimer = duration;
        bannerGameObject.SetActive(true);
    }

    private void Hide()
    {
        bannerGameObject.SetActive(false);
    }
}
