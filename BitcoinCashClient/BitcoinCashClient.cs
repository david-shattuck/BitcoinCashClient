using BitcoinCash.Client;
using BitcoinCash.Core;
using BitcoinCash.Models;
using SharpCashAddr;

namespace BitcoinCash
{
    /// <summary>
    /// Create or fetch Bitcoin Cash wallets
    /// </summary>
    public class BitcoinCashClient
    {
        private string? _defaultCurrency;
        private string? _apiKey;
        private readonly Network _network = Networks.Mainnet;
        private const int MaxTokenBalanceAddresses = 100;

        /// <summary>
        /// Instantiate BchClient with default options
        /// </summary>
        public BitcoinCashClient() => SetOptions();

        /// <summary>
        /// Instantiate BchClient with custom options
        /// </summary>
        /// <param name="options">Configuration object with desired options set</param>
        public BitcoinCashClient(ClientOptions options) => SetOptions(options);

        /// <summary>
        /// Generates a new API key. Each key has a BCH address. To activate
        /// the key, send BCH to the address. Then pass in the secret as an option when
        /// you instantiate the BCH client. The API will process your requests until the
        /// funds you sent run out. You can send more BCH to the address at any time
        /// to buy additional requests. The cost per request starts at $0.0015 but decreases
        /// if purchased in bulk.
        /// </summary>
        /// <returns>A newly created API key</returns>
        public static async Task<ApiKey> GetApiKey() => await ApiClient.GetApiKey();

        /// <summary>
        /// Get info about the currently-loaded API key
        /// </summary>
        /// <returns>Information about the API key</returns>
        public async Task<ApiKey> GetApiKeyInfo()
        {
            if (!IsApiKeySet())
                throw new Exception("API Key Not set. Call GetApiKey() to get one and instantiate the client with it.");

            return await ApiClient.GetApiKeyInfo(_apiKey!);
        }

        /// <summary>
        /// Generate a new private key and its associated public address
        /// </summary>
        /// <returns>A new empty wallet</returns>
        public Wallet GetWallet()
        {
            var rawKey = new Key();
            var secret = rawKey.GetBitcoinSecret(_network);
            var address = secret.GetAddress(ScriptPubKeyType.Legacy);
            var tokenAddress = secret.GetAddress(ScriptPubKeyType.TokenAware);

            return new Wallet
            {
                PrivateKey = secret.ToString(),
                PublicAddress = address.ToString(),
                TokenAddress = tokenAddress.ToString(),
                utxos = [],
                Value = 0,
                ValueCurrency = _defaultCurrency
            };
        }

        /// <summary>
        /// Get the wallet associated with the given private key
        /// </summary>
        /// <param name="privateKey">Any valid BCH wallet private key</param>
        /// <returns>A live wallet, including its public address, sendable balance, value, and utxos</returns>
        public async Task<Wallet> GetWallet(string privateKey) => (await GetWallets([privateKey])).First();

        /// <summary>
        /// Get the list of wallets associated with the given private keys
        /// </summary>
        /// <param name="privateKeys">A list of valid BCH wallet private keys</param>
        /// <returns>A list of live wallets, including their public addresses, sendable balances, values, and utxos</returns>
        public async Task<List<Wallet>> GetWallets(List<string> privateKeys)
        {
            var wallets = new List<Wallet>();

            foreach (var key in privateKeys)
            {
                var secret = new BitcoinSecret(key, _network);
                var address = secret.GetAddress(ScriptPubKeyType.Legacy).ToString();
                var tokenAddress = secret.GetAddress(ScriptPubKeyType.TokenAware).ToString();

                wallets.Add(new Wallet
                {
                    PrivateKey = key,
                    PublicAddress = address,
                    TokenAddress = tokenAddress
                });
            }

            return await FillWalletInfo(wallets);
        }

        /// <summary>
        /// Get the wallet associated with the given public address
        /// </summary>
        /// <param name="address">Any valid BCH public address</param>
        /// <returns>A read-only wallet, including its balance, value, and utxos</returns>
        public async Task<Wallet> GetWalletByAddress(string address) => (await GetWalletsByAddresses([address])).First();

        /// <summary>
        /// Get the wallets associated with the given public addresses
        /// </summary>
        /// <param name="addresses">A list of valid BCH public addresses</param>
        /// <returns>A list of read-only wallets, including their balances, values, and utxos</returns>
        /// <exception cref="FormatException">One of the addresses is not a valid BCH address</exception>
        public async Task<List<Wallet>> GetWalletsByAddresses(List<string> addresses)
        {
            var wallets = addresses.Select(a =>
            {
                var address = GetCashAddr(a);

                if (address == string.Empty)
                    throw new FormatException($"Invalid BCH address: {a}");

                return new Wallet
                {
                    PublicAddress = address,
                    TokenAddress = _network.GetTokenAddress(address).ToString()
                };
            }).ToList();

            return await FillWalletInfo(wallets);
        }

        /// <summary>
        /// Get the current balances of all addresses in the provided list that have balances
        /// </summary>
        /// <param name="addresses">The list of addresses to be checked</param>
        /// <returns>A list that includes every address that has a non-0 balance along with its associated balance</returns>
        public async Task<List<KeyValuePair<string, long>>> GetWalletBalances(List<string> addresses)
        {
            if (addresses.Count == 0)
                return [];

            if (!IsApiKeySet())
                throw new Exception("Missing API Key. Call GetApiKey() to get one.");

            var balances = await ApiClient.GetWalletBalances(addresses, _apiKey!);

            return [.. balances.Select(b => new KeyValuePair<string, long>(GetCashAddr(b.Key), b.Value))];
        }

        /// <summary>
        /// Get the current balances of one fungible CashToken for all addresses in the provided list that hold it.
        /// Tokens held by a utxo that also holds an NFT are not counted, because they cannot (yet) be sent by this library.
        /// Uses one API key request for every 10 addresses checked, rounded up
        /// </summary>
        /// <param name="addresses">The list of addresses to be checked (limit 100). Standard and token-aware addresses are both accepted</param>
        /// <param name="tokenId">The token category (token id) in hex, as found in FungibleToken.Category</param>
        /// <returns>A list that includes every address that holds the token, in token-aware CashAddr format, along with its balance
        /// in base units (not adjusted for decimal places, the same units as FungibleToken.Balance)</returns>
        /// <exception cref="FormatException">One of the addresses is not a valid BCH address</exception>
        /// <exception cref="ArgumentException">More than 100 different addresses were provided</exception>
        public async Task<List<KeyValuePair<string, long>>> GetTokenBalances(List<string> addresses, string tokenId)
        {
            if (addresses.Count == 0)
                return [];

            if (!IsApiKeySet())
                throw new Exception("Missing API Key. Call GetApiKey() to get one.");

            var cashAddrs = addresses.Select(a =>
            {
                var address = GetCashAddr(a);

                if (address == string.Empty)
                    throw new FormatException($"Invalid BCH address: {a}");

                return address;
            }).Distinct().ToList();

            if (cashAddrs.Count > MaxTokenBalanceAddresses)
                throw new ArgumentException($"No more than {MaxTokenBalanceAddresses} addresses can be checked at a time", nameof(addresses));

            var balances = await ApiClient.GetTokenBalances(cashAddrs, tokenId, _apiKey!);

            return [.. balances.Select(b => new KeyValuePair<string, long>(_network.GetTokenAddress(b.Key).ToString(), b.Value))];
        }

        /// <summary>
        /// Get the list of tx hashes from provided list that exist in the blockchain or mempool
        /// </summary>
        /// <param name="txHashes">The list of transaction hashes to be checked</param>
        /// <returns>A list of transaction hashes that exist in the blockchain or mempool</returns>
        public async Task<List<string>> GetValidTxHashes(List<string> txHashes)
        {
            if (txHashes.Count == 0)
                return [];

            if (!IsApiKeySet())
                throw new Exception("Missing API Key. Call GetApiKey() to get one.");

            return await ApiClient.GetValidTxHashes(txHashes, _apiKey!);
        }

        /// <summary>
        /// Convert a BCH address in any valid format into CashAddr. Token-aware addresses
        /// are converted to their standard form
        /// </summary>
        /// <param name="address">Any legacy, modern or token-aware BCH address</param>
        /// <returns>A standard CashAddr format BCH address or an empty string if input was invalid</returns>
        public string GetCashAddr(string address)
        {
            if (address.StartsWith('1') || address.StartsWith('3'))
                address = address.ToCashAddress();

            if (!address.StartsWith("bitcoincash:"))
                address = string.Concat("bitcoincash:", address);

            try
            {
                return _network.GetStandardAddress(address).ToString();
            }
            catch (Exception)
            {
                return string.Empty;
            }
        }

        /// <summary>
        /// Check to see if given string is valid BCH address
        /// </summary>
        /// <param name="address">The address to check</param>
        /// <returns>True if address is valid, otherwise false</returns>
        public bool IsAddressValid(string address)
        {
            try
            {
                BitcoinAddress.Create(address, _network);
                return true;
            } catch (Exception)
            {
                return false;
            }
        }

        /// <summary>
        /// Get the current market value of BCH in the default fiat currency
        /// </summary>
        /// <returns>The current fiat value of BCH</returns>
        public async Task<decimal> GetFiatValue() => await ApiClient.GetFiatValue(_defaultCurrency!);

        /// <summary>
        /// Get the current market value of BCH in the specified fiat currency
        /// </summary>
        /// <param name="currency">A Currency object from BitcoinCash.Models.Currency</param>
        /// <returns>The current fiat value of BCH</returns>
        public async Task<decimal> GetFiatValue(Currency currency)
        {
            ValidateFiat(currency);

            return await ApiClient.GetFiatValue(currency.Value);
        }

        private async Task<List<Wallet>> FillWalletInfo(List<Wallet> wallets)
        {
            if (!IsApiKeySet())
                throw new Exception("Missing API Key. Call GetApiKey() to get one.");

            var addresses = wallets.Select(w => w.PublicAddress).ToList();

            var filledWallets = await ApiClient.GetWalletInfo(addresses!, _defaultCurrency!, _apiKey!);

            return [.. wallets.Select(w =>
            {
                var filledWallet = filledWallets.FirstOrDefault(fw => fw.PublicAddress == w.PublicAddress);
                if (filledWallet == null)
                    return w;

                filledWallet.PrivateKey = w.PrivateKey;
                filledWallet.TokenAddress = w.TokenAddress;

                return filledWallet;
            })];
        }

        private bool IsApiKeySet() => !string.IsNullOrWhiteSpace(_apiKey);

        private void SetOptions()
        {
            var options = new ClientOptions
            {
                Currency = Currency.USDollar
            };

            SetOptions(options);
        }

        private void SetOptions(ClientOptions options)
        {
            ValidateOptions(options);

            _defaultCurrency = options.Currency != null ? options.Currency.Value : Currency.USDollar.Value;

            if (!string.IsNullOrWhiteSpace(options.ApiKey))
                _apiKey = options.ApiKey;
        }

        private void ValidateOptions(ClientOptions options)
        {
            if (options.Currency != null)
                ValidateFiat(options.Currency);
        }

        private static void ValidateFiat(Currency currency)
        {
            if (currency.Value == Currency.BitcoinCash.Value ||
                currency.Value == Currency.Satoshis.Value)
                throw new Exception("BCH cannot be used for fiat value pair");
        }
    }
}