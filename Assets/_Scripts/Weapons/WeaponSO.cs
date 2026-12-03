using System;
using System.Collections.Generic;
using UnityEngine;

//Immutable blueprint of a weapon. Runtime state lives in the Weapon it creates, never here.
public abstract class WeaponSO : ScriptableObject
{
    //Ingredient X loads this weapon with N shells
    [Serializable]
    public struct AmmoSource
    {
        public KitchenObjectSO kitchenObjectSO;
        public int shells;
    }

    public string weaponName;
    public Sprite weaponIcon;

    [Header("Ammo")]
    [Min(1)] public int clipSize = 6;
    [Min(0)] public int startingAmmo = 6;
    [Tooltip("Seconds without shooting after a reload")]
    [Min(0f)] public float reloadTime;
    [Tooltip("Ingredients this weapon accepts as ammo and how many shells each one loads")]
    public List<AmmoSource> ammoSourceList = new List<AmmoSource>();

    [Header("Shot")]
    [Tooltip("Shots per second")]
    [Min(0.01f)] public float fireRate = 1.4f;
    [Tooltip("Keeps shooting while the fire button is held")]
    public bool holdToFire;
    public float range = 7f;
    public float knockbackForce = 16f;
    [Tooltip("Hunger removed per hit (the bar goes up to CustomerManager.RAGE_MAX = 120). Anger is not affected; " +
             "the customer only leaves when hunger reaches 0. Default 120 = one hit always feeds.")]
    [Min(0f)] public float hungerReduction = 120f;

    [Header("Visuals")]
    [Min(1)] public int pelletCount = 1;
    public float pelletSpreadAngle;

    //False when this weapon does not take that ingredient as ammo
    public bool TryGetShells(KitchenObjectSO kitchenObjectSO, out int shells)
    {
        foreach (AmmoSource ammoSource in ammoSourceList)
        {
            if (ammoSource.kitchenObjectSO == kitchenObjectSO)
            {
                shells = ammoSource.shells;
                return true;
            }
        }
        shells = 0;
        return false;
    }

    //Factory method: each concrete SO knows which runtime Weapon it describes
    public abstract Weapon CreateWeapon(IWeaponTarget target);
}
