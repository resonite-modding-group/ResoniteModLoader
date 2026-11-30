using FrooxEngine;
using System.Globalization;
using System.Text.Json;
using LocaleResource = Elements.Assets.LocaleResource;
using Stream = System.IO.Stream;

namespace ResoniteModLoader.Locale;

internal static class LocaleLoader {
	internal static void InitLocales() {
		Engine.Current.LocalesUpdated += DelayedLocaleUpdate; //When Vanilla locales are updated on the filesystem
		Settings.RegisterValueChanges<LocaleSettings>(LocaleChanged); //When the User changes locale in settings
	}
	private static void LocaleChanged(LocaleSettings setting) {
		DelayedLocaleUpdate();
	}

	private static void DelayedLocaleUpdate() {
		Userspace.UserspaceWorld?.RunInUpdates(15, () => UpdateLocale());
	}

	internal static async void UpdateLocale() {
		var localeResource = Userspace.Current.GetCoreLocale()?.Asset?.Data;
		if (localeResource == null) {
			Logger.WarnInternal("Userspace core locale asset is not loaded.");
			return;
		}

		CultureInfo? targetLocale = null;
		try {
			var targetLocaleString = Settings.GetActiveSetting<LocaleSettings>()!.ActiveLocaleCode;
			if (string.IsNullOrWhiteSpace(targetLocaleString)) {
				Logger.WarnInternal("Locale code empty or null when reading from LocaleSettings");
				return;
			}
			targetLocale = new CultureInfo(targetLocaleString);
			Logger.MsgInternal($"Updating locale to '{targetLocale.Name}'");
		} catch (Exception) {
			Logger.ErrorInternal("Could not find ActiveLocaleCode from LocaleSettings");
		}

		// Has the locale been modified?
		bool success = false;

		Logger.DebugInternal($"Before apply: {Userspace.Current.GetCoreLocale()?.Asset?.Data.MessageCount} Keys");
		try {
			await LoadLocaleData(localeResource, targetLocale, Assembly.GetExecutingAssembly(), typeof(LocaleLoader).Namespace!, "ResoniteModLoader");
			success = true;
		} catch (Exception ex) {
			Logger.ErrorInternal($"Failed to update locale for ResoniteModLoader: {ex}");
		}

		foreach (var mod in ModLoader.Mods()) {
			if (!mod.IsLocalized) continue;
			var modNamespace = mod.GetType().Namespace;
			if (!mod.FinishedLoading || modNamespace == null) continue;
			try {
				await LoadLocaleData(localeResource, targetLocale, mod.ModAssembly!.Assembly, modNamespace + ".Locale", "mod " + mod.Name);
				success = true;
			} catch (Exception ex) {
				Logger.ErrorInternal($"Failed to update locale for mod {mod.Name}: {ex}");
			}
		}

		if (!success) {
			return;
		}

		Logger.DebugInternal($"After apply: {Userspace.Current.GetCoreLocale()?.Asset?.Data.MessageCount} Keys");

		try {
			ReloadCurrentLocale();
		} catch (Exception ex) {
			Logger.ErrorInternal($"Failed to update locale: {ex}");
		}
	}

	private static async Task LoadLocaleData(LocaleResource localeResource, CultureInfo? locale, Assembly assembly, string originNamespace, string originName) {
		// "en-US" is set just after the game loaded, after which it is set to the user preference, like "en".
		if (locale != null && locale.Name != "en-US" && locale.Name != "en") {
			// Try getting locale data for "LANG-COUNTRY" and fall back to "LANG"
			// Example "en-GB": Try "en-gb.json" and fall back to "en.json"
			if (!await LoadLocaleDataResource(localeResource, assembly,
					$"{originNamespace}.{locale.Name.ToLowerInvariant()}.json",
					$"{originNamespace}.{locale.TwoLetterISOLanguageName}.json")
			) {
				Logger.DebugInternal($"Embedded locale resource for '{locale.Name}' not found for {originName}. Using fallback.");
			}
		}

		//Always load fallback locale
		if (!await LoadLocaleDataResource(localeResource, assembly, $"{originNamespace}.en.json")) {
			Logger.WarnInternal($"Embedded locale resource for fallback 'en' not found for {originName}.");
		}
	}

	/// <summary>
	///	Loads a locale file from the given <paramref name="assembly"/>, trying
	/// the different resource names in order, using the first one that exists.
	/// </summary>
	/// <param name="localeResource">Locale to apply the locale data to.</param>
	/// <param name="assembly">Assembly to load the resource from.</param>
	/// <param name="candidates">Resource names to try.</param>
	/// <returns>Whether the resource was found and loaded.</returns>
	private static async Task<bool> LoadLocaleDataResource(LocaleResource localeResource, Assembly assembly, params string[] candidates) {
		Stream? foundStream = null;
		foreach (var c in candidates) {
			foundStream = assembly.GetManifestResourceStream(c);
			if (foundStream != null) { break; }
		}
		if (foundStream == null) {
			return false;
		}
		using var stream = foundStream;
		using var reader = new StreamReader(stream);
		string localeJson = await reader.ReadToEndAsync();
		localeResource.LoadDataAdditively(localeJson);
		return true;
	}

	internal static void ReloadCurrentLocale() {
		var localeProvider = Userspace.UserspaceWorld.GetCoreLocale();
		if (localeProvider?.Asset?.Data != null) {
			var lastOverrideLocale = "";
			if (localeProvider.OverrideLocale.Value != "-") {
				lastOverrideLocale = localeProvider.OverrideLocale.Value;
				localeProvider.OverrideLocale.Value = "-";
				Userspace.UserspaceWorld.RunInUpdates(1, () => {
					localeProvider.OverrideLocale.Value = lastOverrideLocale;
				});
			}
		}
	}

	/// <summary>
	/// Determines if a mod contains any locale data by searching its manifest resources.
	/// </summary>
	/// <param name="mod">The mod to check for locale data.</param>
	/// <remarks>
	/// A single locale with only a dummy entry or no entries is treated as not containing locale data.
	/// Locales are expected to be embedded in the mod and named "{mod.Namespace}.Locale.{locale_identifier}.json"
	/// </remarks>
	/// <returns>True if the mod contains any locale data</returns>
	internal static bool ContainsLocales(ResoniteModBase mod) {
		var type = mod.GetType();
		var prefix = $"{type.Namespace}.Locale.";
		var resources = type.Assembly.GetManifestResourceNames().Where(s =>
			s.StartsWith(prefix, StringComparison.Ordinal)
			&& s.EndsWith(".json", StringComparison.Ordinal)).ToArray();

		// return false when there is none
		// return true when more than one, safe assumption that the mod is localized
		if (resources.Length != 1) {
			return resources.Length > 1;
		}
		// Continues when there is exactly one locale, which may be the dummy example locale
		using var res = type.Assembly.GetManifestResourceStream(resources[0]);
		using var doc = JsonDocument.Parse(res!);
		var content = doc.RootElement.GetProperty("messages");
		var entries = content.EnumerateObject();
		// return false when empty OR only one entry with the name "Dummy", true otherwise
		return entries.Any() && (entries.Count() != 1 || entries.First().Name != "Dummy");
	}
}
