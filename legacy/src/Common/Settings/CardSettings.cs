using System;
using System.Reflection;
using System.Text.Json;

namespace Tinker.Common;

/// <summary>
/// Every Tinker setting (the Workshop's gold per upgrade and whether it sells enchantments). Saved through the
/// settings menu (Tinker.cfg); in co-op the host's copy is sent to everyone. JSON from older versions, with
/// fields since removed (Preset, UpgradeDifficulty, traits), still reads: unknown fields are ignored.
/// </summary>
public sealed class CardSettings
{
	private static readonly JsonSerializerOptions Json = new JsonSerializerOptions
	{
		WriteIndented = false
	};

	/// <summary>Workshop: about what the smallest upgrade on a fresh card or relic costs; bigger ones cost more.</summary>
	public int WorkshopGoldRate { get; set; } = 25;

	/// <summary>Workshop: whether it sells the game's shop enchantments for cards.</summary>
	public bool EnchantmentsEnabled { get; set; } = true;

	public static CardSettings Default()
	{
		return new CardSettings();
	}

	public CardSettings Clone()
	{
		return FromJson(ToJson()) ?? Default();
	}

	public void CopyFrom(CardSettings other)
	{
		CardSettings cardSettings = other.Clone();
		PropertyInfo[] properties = typeof(CardSettings).GetProperties();
		foreach (PropertyInfo propertyInfo in properties)
		{
			if (propertyInfo.CanRead && propertyInfo.CanWrite)
			{
				propertyInfo.SetValue(this, propertyInfo.GetValue(cardSettings));
			}
		}
	}

	private static int Clamp(int v, int min, int max)
	{
		return Math.Max(min, Math.Min(max, v));
	}

	public void Sanitize()
	{
		WorkshopGoldRate = Clamp(WorkshopGoldRate, 1, 200);
	}

	public string ToJson()
	{
		return JsonSerializer.Serialize(this, Json);
	}

	public static CardSettings FromJson(string json)
	{
		if (string.IsNullOrWhiteSpace(json))
		{
			return null;
		}
		try
		{
			CardSettings modSettings = JsonSerializer.Deserialize<CardSettings>(json, Json);
			if (modSettings == null)
			{
				return null;
			}
			modSettings.Sanitize();
			return modSettings;
		}
		catch (JsonException)
		{
			return null;
		}
	}
}
