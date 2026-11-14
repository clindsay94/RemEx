package com.clindsay94.remex.ui.components

import android.graphics.Bitmap
import androidx.annotation.StringRes
import androidx.compose.foundation.Image
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.Lock
import androidx.compose.material.icons.filled.Monitor
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.remember
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Shape
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import com.clindsay94.remex.R
import com.clindsay94.remex.data.DesktopPeekState
import com.clindsay94.remex.ui.screens.RemexLoadingIndicator
import com.clindsay94.remex.ui.theme.DESKTOP_PEEK_CONTAINER_KEY
import com.clindsay94.remex.ui.theme.rememberContainerTransformModifier

/**
 * The live peek of the PC's screen (RemEx-xxz5f), on Home's PC card and the Desktop tab. Tapping it
 * starts the stream, and the picture grows into the stream route's poster. Draws nothing for
 * [DesktopPeekState.Hidden]; the caller keeps its own placeholder for that.
 *
 * A fixed 16:9 frame with the picture fitted inside, so a new picture every two seconds never moves
 * the layout. Theme roles only, so it holds under every seed, dynamic colour and contrast.
 */
@Composable
fun DesktopPeekThumbnail(
    state: DesktopPeekState<Bitmap>,
    onClick: () -> Unit,
    modifier: Modifier = Modifier,
    shape: Shape = MaterialTheme.shapes.large,
) {
    if (state is DesktopPeekState.Hidden) return
    val haptics = rememberRemexHaptics()
    val description = stringResource(R.string.desktop_peek_cd)
    // Locked and Unavailable speak their own notice text; the picture description would be wrong there.
    val describesPicture = state is DesktopPeekState.Image || state is DesktopPeekState.Loading
    Surface(
        onClick = {
            haptics.perform(RemexHapticEvent.Press)
            onClick()
        },
        modifier =
            modifier
                .fillMaxWidth()
                .aspectRatio(16f / 9f)
                .then(rememberContainerTransformModifier(DESKTOP_PEEK_CONTAINER_KEY, shape))
                .semantics { if (describesPicture) contentDescription = description },
        shape = shape,
        color = MaterialTheme.colorScheme.surfaceContainerHighest,
    ) {
        Box(Modifier.fillMaxSize(), contentAlignment = Alignment.Center) {
            when (state) {
                is DesktopPeekState.Image -> {
                    val image = remember(state.image) { state.image.asImageBitmap() }
                    Image(
                        bitmap = image,
                        contentDescription = null /* the Surface carries the description */,
                        contentScale = ContentScale.Fit,
                        modifier = Modifier.fillMaxSize(),
                    )
                }
                DesktopPeekState.Loading -> RemexLoadingIndicator(modifier = Modifier.size(40.dp))
                DesktopPeekState.Locked -> PeekNotice(Icons.Default.Lock, R.string.desktop_peek_locked)
                DesktopPeekState.Unavailable ->
                    PeekNotice(Icons.Default.Monitor, R.string.desktop_peek_unavailable)
                DesktopPeekState.Hidden -> Unit
            }
        }
    }
}

@Composable
private fun PeekNotice(icon: ImageVector, @StringRes text: Int) {
    Column(
        modifier = Modifier.padding(16.dp),
        horizontalAlignment = Alignment.CenterHorizontally,
        verticalArrangement = Arrangement.spacedBy(8.dp),
    ) {
        Surface(
            shape = CircleShape,
            color = MaterialTheme.colorScheme.secondaryContainer,
            contentColor = MaterialTheme.colorScheme.onSecondaryContainer,
        ) {
            Icon(icon, contentDescription = null, modifier = Modifier.padding(12.dp).size(28.dp))
        }
        Text(
            stringResource(text),
            style = MaterialTheme.typography.bodyMedium,
            color = MaterialTheme.colorScheme.onSurfaceVariant,
            textAlign = TextAlign.Center,
        )
    }
}
