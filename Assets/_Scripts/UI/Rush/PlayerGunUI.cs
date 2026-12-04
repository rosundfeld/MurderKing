using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

//Local player's gun: weapon name and icon, ammo counter (+ team reserve) and one icon per shell. Event driven.
public class PlayerGunUI : MonoBehaviour
{
    [SerializeField] private TextMeshProUGUI shellsText;
    [SerializeField] private Transform shellContainer;
    [SerializeField] private Image shellTemplate;
    [SerializeField] private TextMeshProUGUI weaponNameText;
    [SerializeField] private Image weaponIconImage;
    [SerializeField] private Color shellFullColor = new Color(0.85f, 0.35f, 0.2f);
    [SerializeField] private Color shellEmptyColor = new Color(1f, 1f, 1f, 0.15f);

    private PlayerGun playerGun;
    private readonly List<Image> shellImageList = new List<Image>();
    private HorizontalLayoutGroup shellLayoutGroup;
    private float originalShellSpacing;
    private AmmoData lastAmmoData;

    private void Awake()
    {
        shellTemplate.gameObject.SetActive(false);
        //Shells left in the container for editor preview would duplicate the pooled ones
        foreach (Transform child in shellContainer)
        {
            if (child != shellTemplate.transform)
            {
                Destroy(child.gameObject);
            }
        }
        shellLayoutGroup = shellContainer.GetComponent<HorizontalLayoutGroup>();
        if (shellLayoutGroup != null)
        {
            originalShellSpacing = shellLayoutGroup.spacing;
        }
    }

    private void Start()
    {
        //Hidden until the local player's gun exists
        Hide();
        if (PlayerGun.LocalInstance != null)
        {
            Bind(PlayerGun.LocalInstance);
        }
        else
        {
            PlayerGun.OnLocalInstanceSpawned += Bind;
        }
    }

    private void OnDestroy()
    {
        PlayerGun.OnLocalInstanceSpawned -= Bind;
        if (RushEconomy.Instance != null)
        {
            RushEconomy.Instance.OnAmmoReserveChanged -= RushEconomy_OnAmmoReserveChanged;
        }
        if (playerGun != null)
        {
            playerGun.OnActiveWeaponChanged -= PlayerGun_OnActiveWeaponChanged;
            playerGun.OnAmmoChanged -= PlayerGun_OnAmmoChanged;
        }
    }

    private void Bind(PlayerGun playerGun)
    {
        this.playerGun = playerGun;
        playerGun.OnActiveWeaponChanged += PlayerGun_OnActiveWeaponChanged;
        playerGun.OnAmmoChanged += PlayerGun_OnAmmoChanged;
        if (RushEconomy.Instance != null)
        {
            RushEconomy.Instance.OnAmmoReserveChanged += RushEconomy_OnAmmoReserveChanged;
        }

        //Initial state, read once
        Weapon activeWeapon = playerGun.GetActiveWeapon();
        PlayerGun_OnActiveWeaponChanged(activeWeapon);
        PlayerGun_OnAmmoChanged(activeWeapon.GetAmmoData());
        Show();
    }

    private void PlayerGun_OnActiveWeaponChanged(Weapon weapon)
    {
        //Both are new fields: null until they are wired in the Inspector, and the ammo counter must keep working
        if (weaponNameText != null)
        {
            weaponNameText.text = weapon.Data.weaponName;
        }
        if (weaponIconImage != null)
        {
            weaponIconImage.sprite = weapon.Data.weaponIcon;
            weaponIconImage.enabled = weapon.Data.weaponIcon != null;
        }
    }

    private void RushEconomy_OnAmmoReserveChanged(object sender, System.EventArgs e)
    {
        PlayerGun_OnAmmoChanged(lastAmmoData);
    }

    private void PlayerGun_OnAmmoChanged(AmmoData ammoData)
    {
        lastAmmoData = ammoData;
        shellsText.text = $"{ammoData.ammoInClip}/{ammoData.clipSize}";
        if (RushEconomy.Instance != null)
        {
            shellsText.text += $"  +{RushEconomy.Instance.GetAmmoReserve()}";
        }
        if (shellLayoutGroup != null)
        {
            shellLayoutGroup.spacing = originalShellSpacing / Mathf.Sqrt(Mathf.Max(1, ammoData.clipSize));
        }

        //Clip sizes differ between weapons: grow the pool as needed and hide what is left over
        while (shellImageList.Count < ammoData.clipSize)
        {
            shellImageList.Add(Instantiate(shellTemplate, shellContainer));
        }
        for (int i = 0; i < shellImageList.Count; i++)
        {
            shellImageList[i].gameObject.SetActive(i < ammoData.clipSize);
            shellImageList[i].color = i < ammoData.ammoInClip ? shellFullColor : shellEmptyColor;
        }
    }

    private void Show()
    {
        gameObject.SetActive(true);
    }

    private void Hide()
    {
        gameObject.SetActive(false);
    }
}
